using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Domain;
using Hospital.Data;

namespace Hospital.Clinical.Infrastructure.Persistence;

/// <summary>Triage measurements against a visit.</summary>
/// <remarks>
/// <para>
/// APPEND-ONLY. A second set of vitals on a visit is a second ROW, never an
/// edit of the first: the question a chart answers is "what was this patient's
/// temperature at four o'clock", and an update throws that away. Correcting a
/// mistyped reading is a void plus a new row, the same shape as everything else
/// on this node.
/// </para>
/// <para>
/// BMI IS WRITTEN, NOT COMPUTED ON READ, because it is a column the cloud also
/// writes and the two must agree. <see cref="VitalSigns.Bmi"/> is the one
/// implementation; the service calls it and hands the answer here.
/// </para>
/// </remarks>
public sealed class VitalsRepository
{
    private const string Select = "SELECT * FROM hms_vitals";

    private readonly IDatabasePort _db;

    public VitalsRepository(IDatabasePort db) => _db = db ?? throw new ArgumentNullException(nameof(db));

    /// <summary>Write one set. Called inside a unit of work.</summary>
    public async Task InsertAsync(
        string id,
        RecordVitalsRequest request,
        double? bmi,
        WriteStamp stamp,
        CancellationToken cancellationToken = default)
    {
        var values = stamp.InsertColumns();

        values["id"] = id;
        values["visit_id"] = request.VisitId;
        values["weight"] = request.Weight;
        values["height"] = request.Height;
        values["bmi"] = bmi;
        values["temperature"] = request.Temperature;
        values["bp_systolic"] = request.BpSystolic;
        values["bp_diastolic"] = request.BpDiastolic;
        values["pulse"] = request.Pulse;
        values["resp_rate"] = request.RespRate;
        values["spo2"] = request.Spo2;
        values["blood_sugar"] = request.BloodSugar;
        values["muac"] = request.Muac;
        values["oedema"] = Text(request.Oedema);
        values["nutrition_status"] = Text(request.NutritionStatus);
        values["nutrition_reason"] = Text(request.NutritionReason);
        values["triage_category"] = Text(request.TriageCategory);

        // INTEGER COLUMNS, not booleans: SQLite has no boolean type and the
        // cloud reads these as 0/1. A true written as "True" by a driver would
        // be a string in a column every other reader treats as a number.
        values["has_fever"] = request.HasFever is null ? null : request.HasFever.Value ? 1 : 0;
        values["pv_bleeding"] = request.PvBleeding is null ? null : request.PvBleeding.Value ? 1 : 0;

        values["notes"] = Text(request.Notes);

        // THE TIME THE UNIT OF WORK STAMPED, not a second DateTime.UtcNow. Two
        // calls to the clock inside one write produce rows that disagree about
        // when the write happened, and the one a chart sorts by is whichever
        // column it picked.
        values["recorded_at"] = stamp.At;
        values["recorded_by"] = stamp.UserId;

        var columns = new List<string>(values.Keys);

        await _db.ExecuteAsync(
            $"INSERT INTO hms_vitals ({string.Join(", ", columns.ConvertAll(c => "\"" + c + "\""))}) "
            + $"VALUES ({string.Join(", ", columns.ConvertAll(c => ":" + c))})",
            values,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Every set recorded on a visit, newest first.</summary>
    public async Task<IReadOnlyList<VitalsDto>> ForVisitAsync(
        string visitId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            Select + """
             WHERE visit_id = :visit AND is_voided = 0

             -- rev BREAKS THE TIE, and it has to be rev rather than id.
             -- recorded_at has ONE-SECOND granularity, so two sets taken in the
             -- same second tie — and an id tiebreak is a random GUID, which
             -- orders them arbitrarily. "The latest vitals" would then be
             -- whichever sorted higher, which is not the later one and is not
             -- even stable in meaning. rev is reserved per write and strictly
             -- increases (UnitOfWork.NextRevAsync), so it IS write order.
             ORDER BY recorded_at DESC, rev DESC
            """,
            new Dictionary<string, object?> { ["visit"] = visitId },
            cancellationToken).ConfigureAwait(false);

        var vitals = new List<VitalsDto>(rows.Count);

        foreach (var row in rows)
        {
            vitals.Add(Map(row));
        }

        return vitals;
    }

    /// <summary>
    /// The most recent set for each of several visits, keyed by visit id.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ONE QUERY FOR THE WHOLE PAGE, not one per row. A queue of forty would
    /// otherwise be forty-one round trips, and the triage queue is the screen
    /// that is open all day and polled every twenty seconds.
    /// </para>
    /// <para>
    /// The ids are bound as parameters, one each — never interpolated. They
    /// come from rows this node just read, but "it came from the database" is
    /// exactly the assumption that makes second-order injection work, and on a
    /// SYNCED table the rows came from somewhere else entirely.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyDictionary<string, VitalsDto>> LatestForVisitsAsync(
        IReadOnlyList<string> visitIds,
        CancellationToken cancellationToken = default)
    {
        var latest = new Dictionary<string, VitalsDto>(StringComparer.Ordinal);

        if (visitIds.Count == 0)
        {
            return latest;
        }

        var binds = new Dictionary<string, object?>(visitIds.Count);
        var names = new List<string>(visitIds.Count);

        for (var i = 0; i < visitIds.Count; i++)
        {
            var name = "v" + i.ToString(CultureInfo.InvariantCulture);

            names.Add(":" + name);
            binds[name] = visitIds[i];
        }

        var rows = await _db.QueryAsync(
            Select + $" WHERE visit_id IN ({string.Join(", ", names)}) AND is_voided = 0 "
            + "ORDER BY recorded_at ASC, rev ASC",
            binds,
            cancellationToken).ConfigureAwait(false);

        // OLDEST FIRST AND OVERWRITE, so the last write per visit is the newest
        // one. Sorting newest-first and skipping would need a Contains check per
        // row; this way the ordering does the work and cannot disagree with
        // LatestAsync, which sorts the same columns the other way.
        foreach (var row in rows)
        {
            var mapped = Map(row);

            if (mapped.VisitId.Length > 0)
            {
                latest[mapped.VisitId] = mapped;
            }
        }

        return latest;
    }

    /// <summary>The most recent set on a visit, or null.</summary>
    public async Task<VitalsDto?> LatestAsync(string visitId, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            Select + " WHERE visit_id = :visit AND is_voided = 0 ORDER BY recorded_at DESC, rev DESC LIMIT 1",
            new Dictionary<string, object?> { ["visit"] = visitId },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : Map(row);
    }

    /// <summary>
    /// Void a set of vitals. Called inside a unit of work.
    /// </summary>
    /// <remarks>
    /// <para>
    /// VOIDED, NOT DELETED, AND THIS TABLE IS WHY THE DISTINCTION MATTERS.
    /// <c>hms_vitals</c> is append-only by design — a second reading does not
    /// replace the first, it joins it — so a set typed onto the wrong patient
    /// cannot be corrected by overwriting. Before this existed there was no
    /// write path in the whole node that set <c>is_voided</c>, while every read
    /// filtered on it: the flag was enforced and unreachable, so a wrong
    /// reading stayed on a patient's chart for ever and the node's own queue
    /// went on sorting by it.
    /// </para>
    /// <para>
    /// THE COLUMN SET IS THE CLOUD'S <c>HospitalRepository::voidRow()</c>, field
    /// for field, including the <c>is_voided = 0</c> guard in the WHERE — so
    /// voiding twice reports "already done" rather than rewriting who did it and
    /// when.
    /// </para>
    /// </remarks>
    public async Task<int> VoidAsync(
        string id,
        string reason,
        WriteStamp stamp,
        CancellationToken cancellationToken = default)
    {
        return await _db.ExecuteAsync(
            """
            UPDATE hms_vitals
               SET is_voided = 1, void_reason = :reason, voided_by = :voided_by, voided_at = :voided_at,
                   rev = :rev, device_id = :device_id, updated_at = :updated_at, updated_by = :updated_by
             WHERE id = :where_id AND is_voided = 0
            """,
            new Dictionary<string, object?>
            {
                ["reason"] = reason,
                ["voided_by"] = stamp.UserId,
                ["voided_at"] = stamp.At,
                ["rev"] = stamp.Rev,
                ["device_id"] = stamp.DeviceId,
                ["updated_at"] = stamp.At,
                ["updated_by"] = stamp.UserId,
                ["where_id"] = id,
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The visit a set of vitals belongs to, or null if there is no such set.</summary>
    public async Task<string?> VisitOfAsync(string id, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            "SELECT visit_id FROM hms_vitals WHERE id = :id AND is_voided = 0",
            new Dictionary<string, object?> { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        return row?.Field<string>("visit_id");
    }

    internal static VitalsDto Map(IDataRow row)
    {
        var measurements = new Dictionary<string, double?>(StringComparer.Ordinal)
        {
            ["temperature"] = Real(row, "temperature"),
            ["bp_systolic"] = Whole(row, "bp_systolic"),
            ["bp_diastolic"] = Whole(row, "bp_diastolic"),
            ["pulse"] = Whole(row, "pulse"),
            ["resp_rate"] = Whole(row, "resp_rate"),
            ["spo2"] = Real(row, "spo2"),
            ["blood_sugar"] = Real(row, "blood_sugar"),
        };

        return new VitalsDto
        {
            Id = row.Field<string>("id") ?? "",
            VisitId = row.Field<string>("visit_id") ?? "",
            Weight = Real(row, "weight"),
            Height = Real(row, "height"),
            Bmi = Real(row, "bmi"),
            Temperature = Real(row, "temperature"),
            BpSystolic = (int?)Whole(row, "bp_systolic"),
            BpDiastolic = (int?)Whole(row, "bp_diastolic"),
            Pulse = (int?)Whole(row, "pulse"),
            RespRate = (int?)Whole(row, "resp_rate"),
            Spo2 = Real(row, "spo2"),
            BloodSugar = Real(row, "blood_sugar"),
            Muac = Real(row, "muac"),
            Oedema = row.Field<string>("oedema"),
            NutritionStatus = row.Field<string>("nutrition_status"),
            NutritionReason = row.Field<string>("nutrition_reason"),
            TriageCategory = row.Field<string>("triage_category"),
            HasFever = Flag(row, "has_fever"),
            PvBleeding = Flag(row, "pv_bleeding"),
            Notes = row.Field<string>("notes"),
            RecordedAt = row.Field<string>("recorded_at") ?? "",
            RecordedBy = row.Field<string>("recorded_by"),
            Abnormal = VitalSigns.Abnormal(measurements),
        };
    }

    /// <summary>
    /// A REAL column, read tolerantly.
    /// </summary>
    /// <remarks>
    /// SQLITE IS DYNAMICALLY TYPED and this table is also written by the SYNC,
    /// which inserts whatever JSON the cloud sent — so a weight can arrive as a
    /// string "62.5" into a REAL column and stay a string. Reading it as
    /// <c>double</c> alone would throw on a row this node did not write itself.
    /// Invariant culture, because "62.5" must not become 625 where the decimal
    /// separator is a comma.
    /// </remarks>
    private static double? Real(IDataRow row, string column)
    {
        var value = row[column];

        return value switch
        {
            null => null,
            double d => d,
            float f => f,
            long l => l,
            int i => i,
            decimal m => (double)m,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    private static double? Whole(IDataRow row, string column) => Real(row, column);

    private static bool? Flag(IDataRow row, string column) =>
        Real(row, column) is { } value ? value != 0 : null;

    private static string? Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

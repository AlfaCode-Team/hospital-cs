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

/// <summary>Visits and the queues they sit in.</summary>
public sealed class VisitRepository
{
    /// <summary>
    /// The join every read of a visit needs.
    /// </summary>
    /// <remarks>
    /// A QUEUE SHOWING ONLY A VISIT NUMBER IS USELESS, so the patient's name and
    /// number come with it. It is a LEFT join on purpose: a visit whose patient
    /// row has not arrived yet — possible on a node that pulled visits before
    /// patients, which the catalogue order makes unlikely but not impossible —
    /// should appear in the queue with a blank name rather than vanish from it.
    /// </remarks>
    private const string Select = """
        SELECT v.*, p.full_name AS patient_name, p.patient_no AS patient_no,
               p.sex AS patient_sex, p.age_years AS patient_age_years,
               p.dob AS patient_dob,
               (SELECT t.triage_category FROM hms_vitals t
                 WHERE t.visit_id = v.id AND t.is_voided = 0
                 ORDER BY t.recorded_at DESC, t.rev DESC
                 LIMIT 1) AS triage_category,
               (SELECT l.changed_at FROM hms_visit_status_log l
                 WHERE l.visit_id = v.id AND l.status = v.status AND l.is_voided = 0
                 ORDER BY l.changed_at DESC, l.rev DESC
                 LIMIT 1) AS entered_at
        FROM hms_visits v
        LEFT JOIN hms_patients p ON p.id = v.patient_id
        """;

    /// <summary>
    /// Emergency first, then priority, then everybody else.
    /// </summary>
    /// <remarks>
    /// THE WHOLE POINT OF TRIAGE IS TO REORDER THE QUEUE, and for a while this
    /// did not: the sort was <c>created_at ASC</c> alone, so a patient a nurse
    /// had just marked <c>emergency</c> sat ninth behind eight routine cases
    /// while the screen showed the red chip saying otherwise. That is the one
    /// defect in this file that can reach a patient.
    ///
    /// NULL SORTS WITH 'queue', NOT FIRST OR LAST. A visit nobody has triaged
    /// yet is not urgent and is not de-prioritised either; it takes its turn.
    /// Spelling the three cases out rather than relying on how SQLite orders
    /// NULL in a CASE is deliberate — that is exactly the kind of assumption
    /// that is right on one engine.
    /// </remarks>
    private const string ByUrgencyThenWait = """
         ORDER BY CASE COALESCE(triage_category, '')
                    WHEN 'emergency' THEN 0
                    WHEN 'priority' THEN 1
                    ELSE 2
                  END ASC,
                  COALESCE(entered_at, v.created_at) ASC
        """;

    private readonly IDatabasePort _db;

    public VisitRepository(IDatabasePort db) => _db = db ?? throw new ArgumentNullException(nameof(db));

    public async Task<VisitDto?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            Select + " WHERE v.id = :id AND v.is_voided = 0",
            new Dictionary<string, object?> { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : Map(row);
    }

    /// <summary>
    /// Is there already an open visit for this patient?
    /// </summary>
    /// <remarks>
    /// TWO OPEN VISITS FOR ONE PATIENT IS THE COMMONEST DATA-ENTRY FAULT in an
    /// outpatient department: the patient is sent back to reception, who register
    /// them again, and the charges then split across two bills. The service
    /// refuses it and returns the visit that already exists.
    /// </remarks>
    public async Task<VisitDto?> FindOpenForPatientAsync(
        string patientId,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            Select + """
             WHERE v.patient_id = :patient
               AND v.is_voided = 0
               AND v.status NOT IN (:closed, :cancelled)
             ORDER BY v.created_at DESC
             LIMIT 1
            """,
            new Dictionary<string, object?>
            {
                ["patient"] = patientId,

                // BOTH FINAL STATUSES, not just "closed". A cancelled visit is
                // finished, and treating it as open would block the patient from
                // ever being registered again — reception's commonest action,
                // permanently refused, with "already has an open visit" naming a
                // visit that was cancelled.
                ["closed"] = VisitStatus.Closed,
                ["cancelled"] = VisitStatus.Cancelled,
            },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : Map(row);
    }

    public async Task<IReadOnlyList<VisitDto>> QueueAsync(
        string status,
        int limit,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            Select
            + " WHERE v.status = :status AND v.is_voided = 0 "
            + ByUrgencyThenWait
            + " LIMIT :limit OFFSET :offset",
            new Dictionary<string, object?>
            {
                ["status"] = status,
                ["limit"] = Math.Clamp(limit, 1, 500),
                ["offset"] = Math.Max(0, offset),
            },
            cancellationToken).ConfigureAwait(false);

        var visits = new List<VisitDto>(rows.Count);

        foreach (var row in rows)
        {
            visits.Add(Map(row));
        }

        return visits;
    }

    /// <summary>
    /// How many are waiting in each queue.
    /// </summary>
    /// <remarks>
    /// EVERY QUEUE IS IN THE ANSWER, including the empty ones, filled in from
    /// <see cref="VisitStatus.All"/>. A GROUP BY returns only the statuses that
    /// have a row, so a dashboard built straight off it shows a tile appearing
    /// and disappearing as the last patient leaves a queue — which reads as a
    /// broken screen rather than as an empty queue.
    /// </remarks>
    public async Task<IReadOnlyDictionary<string, int>> QueueCountsAsync(
        CancellationToken cancellationToken = default)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var status in VisitStatus.All)
        {
            counts[status] = 0;
        }

        var rows = await _db.QueryAsync(
            "SELECT status, COUNT(*) AS waiting FROM hms_visits WHERE is_voided = 0 GROUP BY status",
            null,
            cancellationToken).ConfigureAwait(false);

        foreach (var row in rows)
        {
            var status = row.Field<string>("status");

            if (status is { Length: > 0 })
            {
                counts[status] = row.Field<int>("waiting");
            }
        }

        return counts;
    }

    /// <summary>Insert a visit. Called inside a unit of work.</summary>
    public async Task InsertAsync(
        string id,
        string visitNo,
        OpenVisitRequest request,
        string status,
        WriteStamp stamp,
        long consultationFee = 0,
        CancellationToken cancellationToken = default)
    {
        var values = stamp.InsertColumns();

        values["id"] = id;
        values["visit_no"] = visitNo;
        values["patient_id"] = request.PatientId;
        values["type"] = request.Type;
        values["status"] = status;
        values["doctor_id"] = string.IsNullOrWhiteSpace(request.DoctorId) ? null : request.DoctorId;
        values["complaint"] = string.IsNullOrWhiteSpace(request.Complaint) ? null : request.Complaint!.Trim();

        // THE CONSULTATION AND ITS PRICE, AND NOT THE GATE. `fee_required` is
        // left at the column's default of 0 on anything opened here: this node
        // cannot raise the charge, so a gate set from a branch desk would be one
        // nobody at that desk could clear. The service and the snapshotted price
        // still travel, so the cloud knows which consultation was given.
        values["consultation_service_id"] =
            string.IsNullOrWhiteSpace(request.ConsultationServiceId) ? null : request.ConsultationServiceId!.Trim();

        values["consultation_fee"] = consultationFee;

        var columns = new List<string>(values.Keys);
        var names = string.Join(", ", columns.ConvertAll(c => "\"" + c + "\""));
        var binds = string.Join(", ", columns.ConvertAll(c => ":" + c));

        await _db.ExecuteAsync(
            $"INSERT INTO hms_visits ({names}) VALUES ({binds})",
            values,
            cancellationToken).ConfigureAwait(false);

        // THE OPENING MOVE IS A MOVE, AND IT WAS NOT BEING RECORDED. The cloud
        // opens a visit at `registered` and immediately moves it to its first
        // queue, logging that change like any other (VisitService::open →
        // Visit::open + moveTo + releaseStatusChanges). This node wrote the
        // visit straight into its first queue and logged nothing, so the trail
        // for every visit began at its SECOND move and the time a patient
        // entered the triage queue — the number triage sorts by — did not exist.
        await LogStatusAsync(
            id,
            VisitStatus.Registered,
            status,
            "Registered at reception",
            stamp,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Move a visit, and record the move. Called inside a unit of work.</summary>
    public async Task MoveAsync(
        string visitId,
        string from,
        string to,
        string? note,
        WriteStamp stamp,
        CancellationToken cancellationToken = default)
    {
        var values = stamp.UpdateColumns();

        values["status"] = to;
        values["where_id"] = visitId;

        // Guarded on the status we read, so two clerks moving one visit at once
        // cannot both succeed: the second update matches no row, and the service
        // turns that into a conflict rather than a silent overwrite.
        values["expected"] = from;

        var assignments = new List<string>();

        foreach (var key in values.Keys)
        {
            if (key is not ("where_id" or "expected"))
            {
                assignments.Add($"\"{key}\" = :{key}");
            }
        }

        var affected = await _db.ExecuteAsync(
            $"UPDATE hms_visits SET {string.Join(", ", assignments)} "
            + "WHERE id = :where_id AND status = :expected AND is_voided = 0",
            values,
            cancellationToken).ConfigureAwait(false);

        if (affected == 0)
        {
            throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException(
                "That visit has already been moved by somebody else.");
        }

        await LogStatusAsync(visitId, from, to, note, stamp, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One line of a visit's trail. Called inside a unit of work.</summary>
    /// <remarks>
    /// THE LOG ENTRY SHARES THE VISIT'S REVISION, so the move and its record
    /// reach the cloud together. One without the other is a status with no
    /// explanation, or an explanation of a move that did not happen.
    /// </remarks>
    private Task LogStatusAsync(
        string visitId,
        string from,
        string to,
        string? note,
        WriteStamp stamp,
        CancellationToken cancellationToken)
    {
        var log = stamp.InsertColumns();

        log["id"] = UnitOfWork.NewId();
        log["visit_id"] = visitId;
        log["from_status"] = from;

        // "status", NOT "to_status". The column holds where the visit went, and
        // the obvious name for it is not the name it has — checked against the
        // table rather than inferred from "from_status".
        log["status"] = to;
        log["note"] = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        log["changed_at"] = stamp.At;
        log["changed_by"] = stamp.UserId;

        // is_manual MEANS "OUTSIDE THE USUAL ORDER", NOT "A HUMAN DID IT".
        // Checked against the cloud's own Visit entity, which records
        // `!isOnward(from, to)` — so an ordinary handover is 0 and only a
        // cashier or administrator reaching backwards is 1. This was hard-coded
        // to 1 with a comment saying every move here is manual, which marked
        // every normal handover in the hospital as an override and made the
        // flag useless for the one question it exists to answer.
        log["is_manual"] = VisitStatus.IsOnward(from, to) ? 0 : 1;

        var columns = new List<string>(log.Keys);

        return _db.ExecuteAsync(
            $"INSERT INTO hms_visit_status_log ({string.Join(", ", columns.ConvertAll(c => "\"" + c + "\""))}) "
            + $"VALUES ({string.Join(", ", columns.ConvertAll(c => ":" + c))})",
            log,
            cancellationToken);
    }

    /// <summary>A visit's whole trail, newest first.</summary>
    public async Task<IReadOnlyList<VisitMoveDto>> TrailAsync(
        string visitId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            """
            SELECT from_status, status, note, changed_at, changed_by, is_manual
            FROM hms_visit_status_log
            WHERE visit_id = :visit AND is_voided = 0
            ORDER BY changed_at ASC, rev ASC
            """,
            new Dictionary<string, object?> { ["visit"] = visitId },
            cancellationToken).ConfigureAwait(false);

        var trail = new List<VisitMoveDto>(rows.Count);

        foreach (var row in rows)
        {
            var to = row.Field<string>("status") ?? "";

            trail.Add(new VisitMoveDto
            {
                From = row.Field<string>("from_status"),
                To = to,
                ToLabel = VisitStatus.Label(to),
                Note = row.Field<string>("note"),
                At = row.Field<string>("changed_at") ?? "",
                By = row.Field<string>("changed_by"),
                WasManual = row.Field<int>("is_manual") == 1,
            });
        }

        return trail;
    }

    /// <summary>
    /// Fill in the two fields that need a clock.
    /// </summary>
    /// <remarks>
    /// ONE PLACE, SO EVERY READ AGREES. A visit fetched by id, the same visit on
    /// a queue, and the same visit in a triage result must report the same wait;
    /// computing it at three call sites is how they come to disagree by a minute
    /// and look like a bug in the polling.
    /// </remarks>
    internal static VisitDto Waiting(VisitDto visit, DateTimeOffset now)
    {
        var enteredAt = string.IsNullOrEmpty(visit.EnteredAt) ? visit.CreatedAt : visit.EnteredAt;

        return visit with
        {
            EnteredAt = enteredAt,
            WaitingMinutes = LocalStore.MinutesSince(enteredAt, now),
        };
    }

    internal static VisitDto Map(IDataRow row)
    {
        var status = row.Field<string>("status") ?? VisitStatus.Registered;
        var type = row.Field<string>("type") ?? "";

        return new VisitDto
        {
            Id = row.Field<string>("id") ?? "",
            VisitNo = row.Field<string>("visit_no") ?? "",
            PatientId = row.Field<string>("patient_id") ?? "",
            PatientName = row.Field<string>("patient_name") ?? "",
            PatientNo = row.Field<string>("patient_no") ?? "",
            PatientSex = row.Has("patient_sex") ? row.Field<string>("patient_sex") : null,
            PatientAgeYears = row.Has("patient_age_years") ? row.Field<int?>("patient_age_years") : null,
            PatientDob = row.Has("patient_dob") ? row.Field<string>("patient_dob") : null,
            Type = type,
            TypeLabel = VisitType.Label(type),
            Status = status,
            StatusLabel = VisitStatus.Label(status),
            IsFinal = VisitStatus.IsFinal(status),
            DoctorId = row.Field<string>("doctor_id"),
            Complaint = row.Field<string>("complaint"),

            // READ WITH Has(), LIKE THE PATIENT COLUMNS ABOVE. The queue query
            // and the single-visit query do not select the same column list, and
            // a row this mapper is handed may predate the three columns if it
            // came from a node whose store has not taken the schema yet.
            ConsultationServiceId = row.Has("consultation_service_id")
                ? row.Field<string>("consultation_service_id")
                : null,
            ConsultationFee = row.Has("consultation_fee") ? Whole(row, "consultation_fee") : 0,
            FeeRequired = row.Has("fee_required") && Whole(row, "fee_required") != 0,
            CreatedAt = row.Field<string>("created_at") ?? "",

            // WHEN THIS VISIT ENTERED THE QUEUE IT IS IN, which is not when the
            // visit was opened. A patient who has been in the building three
            // hours but reached the doctor two minutes ago has waited two
            // minutes for the doctor, and the doctor's queue is where that
            // number is read. Falls back to created_at for a visit opened
            // before this node wrote an opening log row.
            EnteredAt = row.Has("entered_at") ? row.Field<string>("entered_at") : null,
            NextStatuses = VisitStatus.NextFrom(status),
        };
    }

    /// <summary>
    /// What a consultation costs on this branch's price list, or null if that id
    /// is not one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ASKED OF THE CONSULTATIONS, NOT OF THE WHOLE CATALOGUE. That refuses two
    /// different mistakes with one check, which is the cloud's reasoning in
    /// <c>VisitService::open()</c>: a service id that is not a consultation at
    /// all — the admission fee, a lab test — and one the hospital has withdrawn
    /// from the list. Either would otherwise be snapshotted onto a visit as the
    /// price of a consultation it was not.
    /// </para>
    /// <para>
    /// LOWER(service_type), because this column is also written by the sync and
    /// the cloud stores what reception's form sent — "Consultation" and
    /// "consultation" are the same kind of service and must not be two.
    /// </para>
    /// </remarks>
    public async Task<long?> ConsultationPriceAsync(
        string serviceId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
                """
                SELECT price
                  FROM hms_services
                 WHERE id = :id
                   AND LOWER(service_type) = 'consultation'
                   AND is_active = 1
                   AND is_voided = 0
                """,
                new Dictionary<string, object?>(1) { ["id"] = serviceId },
                cancellationToken)
            .ConfigureAwait(false);

        return rows.Count == 0 ? null : Whole(rows[0], "price");
    }

    /// <summary>What this branch can see has been paid towards a visit's bill.</summary>
    /// <remarks>
    /// The rule and the reasoning are
    /// <see cref="Hospital.Data.Policy.ConsultationFee.PaidTowardsAsync"/>; this
    /// is here only because the gate's two callers reach a repository and not a
    /// database.
    /// </remarks>
    public Task<long> PaidTowardsAsync(string visitId, CancellationToken cancellationToken = default) =>
        Hospital.Data.Policy.ConsultationFee.PaidTowardsAsync(_db, visitId, cancellationToken);

    /// <summary>
    /// The recent paid consultation that earns this patient a free one.
    /// </summary>
    /// <remarks>
    /// Same arrangement as <see cref="PaidTowardsAsync"/>: the rule is
    /// <see cref="Hospital.Data.Policy.ConsultationGrace.FindAsync"/>, and this
    /// exists because the service reaches a repository and not a database.
    /// </remarks>
    public Task<Hospital.Data.Policy.GraceWaiver?> GraceAsync(
        string patientId,
        string? branchId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Hospital.Data.Policy.ConsultationGrace.FindAsync(_db, patientId, branchId, now, cancellationToken);

    /// <summary>Read a whole number out of a column, whatever shape it is in.</summary>
    /// <remarks>
    /// SQLITE IS DYNAMICALLY TYPED AND THIS TABLE IS ALSO WRITTEN BY THE SYNC,
    /// which inserts whatever JSON the cloud sent — so a fee can arrive as the
    /// string "15000" into an INTEGER column and stay a string, and
    /// <c>Field&lt;long&gt;</c> alone would throw on a row this node did not
    /// write itself. The same reasoning as <c>VitalsRepository.Real</c>, which
    /// was written after exactly that happened to a weight.
    /// </remarks>
    private static long Whole(IDataRow row, string column)
    {
        var value = row[column];

        return value switch
        {
            null or DBNull => 0,
            long whole => whole,
            int small => small,
            bool flag => flag ? 1 : 0,
            double real => (long)Math.Round(real, MidpointRounding.AwayFromZero),
            decimal exact => (long)Math.Round(exact, MidpointRounding.AwayFromZero),
            string text when long.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed) => parsed,
            _ => 0,
        };
    }
}

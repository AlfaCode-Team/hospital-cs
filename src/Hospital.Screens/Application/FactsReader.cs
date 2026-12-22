using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>What a screen of figures answers: the figures, and the period they cover.</summary>
public sealed record Figures(
    IReadOnlyDictionary<string, object?> Facts,
    IReadOnlyList<string> Period,
    IReadOnlyDictionary<string, string> Args,
    IReadOnlyDictionary<string, string> Links);

/// <summary>
/// Computes the console's screens of figures — the dashboard, the till, the
/// day's sales, the queues and the rest — from the branch database.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD COMPUTES THESE IN ITS SERVICES, not from a declaration, which is
/// why the generic list engine could not read them and every one of them used
/// to answer "has no query spec". Each method here is a port of one cloud
/// endpoint, and answers the same keys in the same shape, so the console draws
/// both with one renderer and a manager reading the till upstairs and here
/// sees the same figures under the same words.
/// </para>
/// <para>
/// ONE BRANCH. A node holds its own branch's records, so every query is
/// scoped to <c>branch_id = :branch</c> whatever the caller's scope — an owner
/// standing at this branch's desk is reading this branch.
/// </para>
/// <para>
/// DAYS ARE THE HOSPITAL'S DAYS, AND STAMPS ARE UTC. Every timestamp this node
/// writes is UTC (see <see cref="LocalStore.Stamp"/>), and the machine a node
/// runs on keeps the hospital's own time — the console already relies on that
/// to print times. So "today" is the local calendar day, and its bounds are
/// turned into UTC stamps before they are compared with a stored one. Columns
/// a person types (a delivery date, an antenatal contact date) are local and
/// are compared as typed.
/// </para>
/// </remarks>
public sealed partial class FactsReader
{
    private readonly IDatabasePort _db;
    private readonly string _branchId;
    private readonly TimeProvider _time;

    public FactsReader(IDatabasePort db, string branchId, TimeProvider time)
    {
        _db = db;
        _branchId = branchId;
        _time = time;
    }

    public Task<Figures> ReadAsync(
        string screen,
        ListQuery query,
        Caller caller,
        Permit permit,
        CancellationToken cancellationToken) =>
        screen switch
        {
            "dashboard" => DashboardAsync(query, caller, permit, cancellationToken),
            "reports" => Task.FromResult(Reports()),
            "queues" => QueuesAsync(caller, permit, cancellationToken),
            "pos-summary" => SalesSummaryAsync(query, caller, permit, cancellationToken),
            "till" => TillAsync(caller, cancellationToken),
            "screenings" => ScreeningsAsync(query, cancellationToken),
            "morbidity" => MorbidityAsync(query, cancellationToken),
            "maternity-indicators" => MaternityAsync(query, cancellationToken),
            "momo-reconciliation" => MomoAsync(query, cancellationToken),
            "dhis2-connection" => Dhis2Async(cancellationToken),
            "sync" => SyncAsync(cancellationToken),
            "blood-fridge" => FridgeAsync(cancellationToken),
            _ => throw new KeyNotFoundException($"'{screen}' is a screen this node does not compute."),
        };

    // ── Days ──────────────────────────────────────────────────────────────

    /// <summary>Today, on the hospital's calendar.</summary>
    private DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime);

    /// <summary>The UTC stamp of local midnight at the start of <paramref name="day"/>.</summary>
    private string StartOf(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, _time.LocalTimeZone);

        return LocalStore.Stamp(new DateTimeOffset(utc, TimeSpan.Zero));
    }

    /// <summary>The UTC stamp of local midnight at the end of <paramref name="day"/> — exclusive.</summary>
    private string EndOf(DateOnly day) => StartOf(day.AddDays(1));

    private static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A <c>YYYY-MM-DD</c> argument, or the fallback when it was left empty.</summary>
    private static DateOnly Day(string? raw, string field, DateOnly fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return day;
        }

        throw Refuse(field, "Write the date as YYYY-MM-DD.");
    }

    /// <summary>
    /// A from/to range. Left empty it is this month so far — the cloud insists
    /// on both, and a screen that opened on an error until somebody typed two
    /// dates would be a screen nobody opens.
    /// </summary>
    private (DateOnly From, DateOnly To) Range(ListQuery query)
    {
        var today = Today();
        var from = Day(query.From, "from", new DateOnly(today.Year, today.Month, 1));
        var to = Day(query.To, "to", today);

        if (to < from)
        {
            throw Refuse("to", "The end date is before the start date.");
        }

        return (from, to);
    }

    private static ScreenValidationException Refuse(string field, string message) =>
        new(new Dictionary<string, string>(StringComparer.Ordinal) { [field] = message });

    // ── Shapes ────────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<string> NoPeriod = [];
    private static readonly IReadOnlyList<string> OneDay = ["date"];
    private static readonly IReadOnlyList<string> FromTo = ["from", "to"];

    private static readonly IReadOnlyDictionary<string, string> Nothing =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    private static Figures Plain(Dictionary<string, object?> facts) => new(facts, NoPeriod, Nothing, Nothing);

    private static Figures Over(Dictionary<string, object?> facts, DateOnly from, DateOnly to) =>
        new(facts, FromTo, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["from"] = Text(from),
            ["to"] = Text(to),
        }, Nothing);

    private static Figures On(Dictionary<string, object?> facts, DateOnly day) =>
        new(facts, OneDay, new Dictionary<string, string>(StringComparer.Ordinal) { ["date"] = Text(day) }, Nothing);

    private Dictionary<string, object?> Bind(params (string Name, object? Value)[] values)
    {
        var bound = new Dictionary<string, object?>(StringComparer.Ordinal) { ["branch"] = _branchId };

        foreach (var (name, value) in values)
        {
            bound[name] = value;
        }

        return bound;
    }

    private async Task<List<Dictionary<string, object?>>> RowsAsync(
        string sql,
        Dictionary<string, object?> parameters,
        CancellationToken cancellationToken)
    {
        var rows = await _db.QueryAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
        var shaped = new List<Dictionary<string, object?>>(rows.Count);

        foreach (var row in rows)
        {
            var one = new Dictionary<string, object?>(StringComparer.Ordinal);

            foreach (var column in row.Columns)
            {
                one[column] = row[column];
            }

            shaped.Add(one);
        }

        return shaped;
    }

    private async Task<long> CountAsync(
        string sql,
        Dictionary<string, object?> parameters,
        CancellationToken cancellationToken) =>
        await _db.ScalarAsync<long?>(sql, parameters, cancellationToken).ConfigureAwait(false) ?? 0;

    private static long Long(object? value) => value switch
    {
        null => 0,
        long l => l,
        int i => i,
        double d => (long)Math.Round(d),
        decimal m => (long)Math.Round(m),
        string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => Convert.ToInt64(value, CultureInfo.InvariantCulture),
    };
}

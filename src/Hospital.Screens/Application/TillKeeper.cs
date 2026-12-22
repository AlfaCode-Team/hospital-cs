using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// The till: opening, closing and extending a cashier's shift on this node.
/// </summary>
/// <remarks>
/// <para>
/// A PORT OF THE CLOUD'S <c>ShiftService</c> AND <c>ShiftWindow</c>, line for
/// line where it matters. <c>hms_shifts</c> is branch-owned — it is pushed up
/// and never written down — so a till opened in the cloud was never going to
/// reach a branch, and "My till" and "Today's sales" said "No till is open"
/// for ever. The till is the branch's to keep, so the branch keeps it.
/// </para>
/// <para>
/// WHAT IS WORKED OUT, NOT ASKED. The shift type and business date come from
/// the hospital's <c>shift.day_start</c> and <c>shift.night_start</c> settings
/// read on this machine's local clock, and a night shift that crosses
/// midnight keeps the date it STARTED: 02:00 on the 5th belongs to the night of
/// the 4th. The expected cash at close is the opening float plus the cash
/// payments that name the shift, less the expenses paid out of it.
/// </para>
/// <para>
/// THE SAME RULE AS THE CLOUD FOR MONEY: a payment needs an open till
/// (<see cref="RequireOpenAsync"/>), because a payment with no shift appears on
/// no reconciliation and the drawer it went into can never be balanced.
/// </para>
/// </remarks>
public sealed class TillKeeper
{
    public const string Open = "shift.open";
    public const string Close = "shift.close";
    public const string Extend = "shift.extend";

    private readonly IDatabasePort _db;
    private readonly UnitOfWork _work;
    private readonly AuditTrail _audit;
    private readonly string _branchId;
    private readonly TimeProvider _time;

    public TillKeeper(IDatabasePort db, UnitOfWork work, AuditTrail audit, string branchId, TimeProvider? time = null)
    {
        _db = db;
        _work = work;
        _audit = audit;
        _branchId = branchId;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Whether an action is one of the till's own.</summary>
    public static bool Handles(string action) =>
        action is Open or Close or Extend;

    /// <summary>The caller's open till at this branch, or null.</summary>
    public async Task<string?> OpenShiftIdAsync(string? userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        var row = await _db.QueryOneAsync(
                "SELECT id FROM hms_shifts WHERE user_id = :user AND closed_at IS NULL AND is_voided = 0"
                + " AND branch_id = :branch ORDER BY opened_at DESC, rev DESC, id DESC LIMIT 1",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["user"] = userId,
                    ["branch"] = _branchId,
                },
                cancellationToken)
            .ConfigureAwait(false);

        return row is null ? null : Convert.ToString(row["id"], CultureInfo.InvariantCulture);
    }

    /// <summary>The caller's open till, or a refusal that says to open one.</summary>
    public async Task<string> RequireOpenAsync(string? userId, string doing, CancellationToken cancellationToken = default) =>
        await OpenShiftIdAsync(userId, cancellationToken).ConfigureAwait(false)
        ?? throw Refuse($"Open your till before {doing}. Cash is counted per till: Billing › My till › Open my till.");

    /// <summary>Carries out one of the till's actions and answers the shift's id.</summary>
    public Task<string> RunAsync(
        string action,
        string? id,
        IReadOnlyDictionary<string, object?> values,
        Caller caller,
        CancellationToken cancellationToken = default) =>
        action switch
        {
            Open => OpenAsync(values, caller, cancellationToken),
            Close => CloseAsync(values, caller, cancellationToken),
            Extend => ExtendAsync(id, values, caller, cancellationToken),
            _ => throw new NotSupportedException($"'{action}' is not a till action."),
        };

    private async Task<string> OpenAsync(
        IReadOnlyDictionary<string, object?> values,
        Caller caller,
        CancellationToken cancellationToken)
    {
        if (await OpenShiftIdAsync(caller.UserId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Refuse("You already have a till open. Close it before opening another.");
        }

        var opening = Money(values, "opening_float") ?? 0;

        if (opening < 0)
        {
            throw Field("opening_float", "The opening float cannot be below zero.");
        }

        var window = await WindowAsync(cancellationToken).ConfigureAwait(false);
        var now = LocalNow();

        var id = await _work.WriteAsync(
                caller.UserId,
                async stamp =>
                {
                    var shiftId = UnitOfWork.NewId();
                    var row = stamp.InsertColumns();
                    row["id"] = shiftId;
                    row["user_id"] = caller.UserId;
                    row["shift_type"] = window.TypeAt(now);
                    row["business_date"] = window.BusinessDate(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    row["opened_at"] = stamp.At;
                    row["opening_float"] = opening;

                    await InsertAsync("hms_shifts", row, cancellationToken).ConfigureAwait(false);

                    return shiftId;
                },
                cancellationToken)
            .ConfigureAwait(false);

        await _audit.RecordAsync(
                "shift.opened", "shift", id, caller.UserId, caller.Username,
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["opening_float"] = opening },
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return id;
    }

    private async Task<string> CloseAsync(
        IReadOnlyDictionary<string, object?> values,
        Caller caller,
        CancellationToken cancellationToken)
    {
        var shiftId = await OpenShiftIdAsync(caller.UserId, cancellationToken).ConfigureAwait(false)
            ?? throw Refuse("You have no till open.");

        var counted = Money(values, "counted_cash")
            ?? throw Field("counted_cash", "Count the cash in the drawer and enter it.");

        if (counted < 0)
        {
            throw Field("counted_cash", "The cash counted cannot be below zero.");
        }

        var shift = await ShiftAsync(shiftId, cancellationToken).ConfigureAwait(false)
            ?? throw Refuse("You have no till open.");

        var openingFloat = Whole(shift["opening_float"]);
        var received = await CashReceivedAsync(shiftId, cancellationToken).ConfigureAwait(false);
        var paidOut = await CashPaidOutAsync(shiftId, cancellationToken).ConfigureAwait(false);

        // THE CLOUD'S CashReconciliation: expected is never shown below zero,
        // but the difference is taken against the true figure, so paying out
        // more than the drawer held still shows as a shortfall.
        var exact = openingFloat + received - paidOut;
        var expected = Math.Max(0, exact);
        var difference = counted - exact;
        var note = Text(values, "note", 500);

        await _work.WriteAsync(
                caller.UserId,
                async stamp =>
                {
                    var row = stamp.UpdateColumns();
                    row["closed_at"] = stamp.At;
                    row["counted_cash"] = counted;
                    row["expected_cash"] = expected;
                    row["difference"] = difference;
                    row["close_note"] = note;

                    await UpdateAsync("hms_shifts", shiftId, row, cancellationToken).ConfigureAwait(false);

                    // OVER OR SHORT IS TOLD TO THE ADMINISTRATORS, as the cloud
                    // does. hms_notifications is pushed up, so the alert reaches
                    // whoever reads them, here or in the cloud.
                    if (difference != 0)
                    {
                        var notice = stamp.InsertColumns();
                        notice["id"] = UnitOfWork.NewId();
                        notice["audience_role"] = Role.Admin;
                        notice["kind"] = "shift.cash_difference";
                        notice["title"] = string.Format(
                            CultureInfo.InvariantCulture,
                            "Shift closed {0} by {1:N0}",
                            difference > 0 ? "over" : "short",
                            Math.Abs(difference));
                        notice["body"] = $"{caller.Username ?? "A cashier"} closed their shift.";
                        notice["entity"] = "shift";
                        notice["entity_id"] = shiftId;

                        await InsertAsync("hms_notifications", notice, cancellationToken).ConfigureAwait(false);
                    }
                },
                cancellationToken)
            .ConfigureAwait(false);

        await _audit.RecordAsync(
                "shift.closed", "shift", shiftId, caller.UserId, caller.Username,
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["openingFloat"] = openingFloat,
                    ["received"] = received,
                    ["paidOut"] = paidOut,
                    ["expected"] = expected,
                    ["counted"] = counted,
                    ["difference"] = difference,
                },
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return shiftId;
    }

    private async Task<string> ExtendAsync(
        string? id,
        IReadOnlyDictionary<string, object?> values,
        Caller caller,
        CancellationToken cancellationToken)
    {
        var shiftId = Text(values, "shift_id", 64) ?? id;

        if (string.IsNullOrWhiteSpace(shiftId))
        {
            throw Field("shift_id", "Say which till to extend.");
        }

        var shift = await ShiftAsync(shiftId, cancellationToken).ConfigureAwait(false)
            ?? throw Field("shift_id", "That till was not found at this branch.");

        if (shift["closed_at"] is not null and not DBNull)
        {
            throw Refuse("That till is already closed. Its cash has been counted, so there is nothing to extend.");
        }

        var minutes = Money(values, "minutes");

        if (minutes is null or < 1 or > 720)
        {
            throw Field("minutes", "Give between 1 and 720 minutes.");
        }

        var window = await WindowAsync(cancellationToken).ConfigureAwait(false);
        var deadline = window.MustCloseBy(
            Convert.ToString(shift["business_date"], CultureInfo.InvariantCulture),
            Convert.ToString(shift["shift_type"], CultureInfo.InvariantCulture),
            Convert.ToString(shift["extended_until"], CultureInfo.InvariantCulture));

        // HOSPITAL-LOCAL, LIKE THE CLOUD'S. extended_until is a wall-clock time
        // on the hospital's own clock, the same one the shift windows are in.
        var until = deadline.AddMinutes(minutes.Value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        await _work.WriteAsync(
                caller.UserId,
                async stamp =>
                {
                    var row = stamp.UpdateColumns();
                    row["extended_until"] = until;
                    row["extended_by"] = caller.UserId;

                    await UpdateAsync("hms_shifts", shiftId, row, cancellationToken).ConfigureAwait(false);
                },
                cancellationToken)
            .ConfigureAwait(false);

        await _audit.RecordAsync(
                "shift.extended", "shift", shiftId, caller.UserId, caller.Username,
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["minutes"] = minutes,
                    ["until"] = until,
                    ["note"] = Text(values, "note", 255),
                },
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return shiftId;
    }

    /// <summary>
    /// Closes every till at this branch that is past its deadline, uncounted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE CLOUD'S <c>closeOverdue</c>, RUN BY THE NODE ITSELF. The cloud has a
    /// scheduler for this, and it never sees a branch's till until the till is
    /// pushed — so without this a till left open overnight at a branch stayed
    /// open until somebody noticed, and the next day's money landed on it.
    /// </para>
    /// <para>
    /// The till is closed AT ITS DEADLINE, not at the moment this noticed: the
    /// drawer was due then, and a close stamped later would make the till look
    /// as though it had been open for those minutes on purpose. The cash is
    /// not counted, so counted and difference stay empty and the expected cash
    /// is recorded; the administrators are told, because a drawer nobody
    /// counted is exactly what they need to go and count.
    /// </para>
    /// <para>
    /// ONE TILL FAILING DOES NOT STOP THE REST. Each is its own transaction.
    /// </para>
    /// </remarks>
    public async Task<OverdueResult> CloseOverdueAsync(CancellationToken cancellationToken = default)
    {
        var open = await _db.QueryAsync(
                "SELECT * FROM hms_shifts WHERE closed_at IS NULL AND is_voided = 0 AND branch_id = :branch",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["branch"] = _branchId },
                cancellationToken)
            .ConfigureAwait(false);

        if (open.Count == 0)
        {
            return new OverdueResult(0, 0, 0);
        }

        var window = await WindowAsync(cancellationToken).ConfigureAwait(false);
        var now = LocalNow();
        int closed = 0, skipped = 0, failed = 0;

        foreach (var shift in open)
        {
            try
            {
                var deadline = window.MustCloseBy(
                    Convert.ToString(shift["business_date"], CultureInfo.InvariantCulture),
                    Convert.ToString(shift["shift_type"], CultureInfo.InvariantCulture),
                    Convert.ToString(shift["extended_until"], CultureInfo.InvariantCulture));

                if (now < deadline)
                {
                    skipped++;
                    continue;
                }

                await CloseUncountedAsync(shift, deadline, cancellationToken).ConfigureAwait(false);
                closed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                failed++;
            }
        }

        return new OverdueResult(closed, skipped, failed);
    }

    private async Task CloseUncountedAsync(IDataRow shift, DateTime deadline, CancellationToken cancellationToken)
    {
        var shiftId = Convert.ToString(shift["id"], CultureInfo.InvariantCulture)!;
        var received = await CashReceivedAsync(shiftId, cancellationToken).ConfigureAwait(false);
        var paidOut = await CashPaidOutAsync(shiftId, cancellationToken).ConfigureAwait(false);
        var expected = Math.Max(0, Whole(shift["opening_float"]) + received - paidOut);

        // The deadline is on the hospital's clock; the node stores UTC.
        var closedAt = LocalStore.Stamp(new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(deadline, DateTimeKind.Unspecified), _time.LocalTimeZone),
            TimeSpan.Zero));

        await _work.WriteAsync(
                null,
                async stamp =>
                {
                    var row = stamp.UpdateColumns();
                    row["closed_at"] = closedAt;
                    row["counted_cash"] = null;
                    row["expected_cash"] = expected;
                    row["difference"] = null;
                    row["close_note"] = "Closed automatically at the end of the shift. The drawer was not counted.";

                    await UpdateAsync("hms_shifts", shiftId, row, cancellationToken).ConfigureAwait(false);

                    var notice = stamp.InsertColumns();
                    notice["id"] = UnitOfWork.NewId();
                    notice["audience_role"] = Role.Admin;
                    notice["kind"] = "shift.auto_closed";
                    notice["title"] = "A till was closed without being counted";
                    notice["body"] = string.Format(
                        CultureInfo.InvariantCulture,
                        "The {0} shift of {1} was still open past {2:HH:mm}. {3:N0} was expected in the drawer.",
                        Convert.ToString(shift["shift_type"], CultureInfo.InvariantCulture),
                        Convert.ToString(shift["business_date"], CultureInfo.InvariantCulture),
                        deadline,
                        expected);
                    notice["entity"] = "shift";
                    notice["entity_id"] = shiftId;

                    await InsertAsync("hms_notifications", notice, cancellationToken).ConfigureAwait(false);
                },
                cancellationToken)
            .ConfigureAwait(false);

        await _audit.RecordAsync(
                "shift.auto_closed", "shift", shiftId, null, "node",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["expected_cash"] = expected,
                    ["deadline"] = deadline.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                },
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    // ── Reading ──────────────────────────────────────────────────────────────

    private Task<IDataRow?> ShiftAsync(string shiftId, CancellationToken cancellationToken) =>
        _db.QueryOneAsync(
            "SELECT * FROM hms_shifts WHERE id = :id AND branch_id = :branch AND is_voided = 0",
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = shiftId,
                ["branch"] = _branchId,
            },
            cancellationToken);

    private async Task<long> CashReceivedAsync(string shiftId, CancellationToken cancellationToken) =>
        Whole(await _db.ScalarAsync<object?>(
                "SELECT COALESCE(SUM(amount), 0) FROM hms_payments"
                + " WHERE shift_id = :shift AND is_voided = 0 AND method = 'cash'",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["shift"] = shiftId },
                cancellationToken)
            .ConfigureAwait(false));

    private async Task<long> CashPaidOutAsync(string shiftId, CancellationToken cancellationToken) =>
        Whole(await _db.ScalarAsync<object?>(
                "SELECT COALESCE(SUM(amount), 0) FROM hms_expenses WHERE paid_from_shift_id = :shift AND is_voided = 0",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["shift"] = shiftId },
                cancellationToken)
            .ConfigureAwait(false));

    private async Task<ShiftWindow> WindowAsync(CancellationToken cancellationToken)
    {
        var day = await ClockAsync("shift.day_start", cancellationToken).ConfigureAwait(false);
        var night = await ClockAsync("shift.night_start", cancellationToken).ConfigureAwait(false);

        return ShiftWindow.Of(day ?? 8 * 60, night ?? 20 * 60);
    }

    private async Task<int?> ClockAsync(string key, CancellationToken cancellationToken)
    {
        var row = await _db.QueryOneAsync(
                "SELECT setting_value FROM hms_settings WHERE setting_key = :key AND is_voided = 0"
                + " AND (branch_id = :branch OR branch_id IS NULL)"
                + " ORDER BY CASE WHEN branch_id IS NULL THEN 1 ELSE 0 END LIMIT 1",
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["key"] = key,
                    ["branch"] = _branchId,
                },
                cancellationToken)
            .ConfigureAwait(false);

        var text = row is null ? null : Convert.ToString(row["setting_value"], CultureInfo.InvariantCulture)?.Trim().Trim('"');

        return TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? (at.Hour * 60) + at.Minute
            : null;
    }

    private DateTime LocalNow() => TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;

    // ── Writing ──────────────────────────────────────────────────────────────

    private Task InsertAsync(string table, Dictionary<string, object?> row, CancellationToken cancellationToken)
    {
        var columns = new List<string>(row.Keys);
        var sql = "INSERT INTO \"" + table + "\" (" + string.Join(", ", columns.ConvertAll(c => '"' + c + '"'))
            + ") VALUES (" + string.Join(", ", columns.ConvertAll(c => ':' + c)) + ")";

        return _db.ExecuteAsync(sql, row, cancellationToken);
    }

    private Task UpdateAsync(string table, string id, Dictionary<string, object?> row, CancellationToken cancellationToken)
    {
        var sql = "UPDATE \"" + table + "\" SET "
            + string.Join(", ", new List<string>(row.Keys).ConvertAll(c => '"' + c + "\" = :" + c))
            + " WHERE id = :id AND branch_id = :branch";

        row["id"] = id;
        row["branch"] = _branchId;

        return _db.ExecuteAsync(sql, row, cancellationToken);
    }

    // ── Values ───────────────────────────────────────────────────────────────

    /// <summary>A whole amount from a form box, or null when the box was left empty.</summary>
    private static long? Money(IReadOnlyDictionary<string, object?> values, string name)
    {
        if (!values.TryGetValue(name, out var value) || value is null)
        {
            return null;
        }

        switch (value)
        {
            case long whole:
                return whole;
            case int small:
                return small;
            case double real:
                return (long)Math.Round(real, MidpointRounding.AwayFromZero);
            case decimal exact:
                return (long)Math.Round(exact, MidpointRounding.AwayFromZero);
        }

        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim().Replace(",", "", StringComparison.Ordinal);

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? (long)Math.Round(parsed, MidpointRounding.AwayFromZero)
            : throw Field(name, "Enter an amount in figures, such as 50000.");
    }

    private static string? Text(IReadOnlyDictionary<string, object?> values, string name, int max)
    {
        if (!values.TryGetValue(name, out var value) || value is null)
        {
            return null;
        }

        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return text.Length > max ? text[..max] : text;
    }

    private static long Whole(object? value) => value switch
    {
        null or DBNull => 0,
        long whole => whole,
        int small => small,
        double real => (long)Math.Round(real, MidpointRounding.AwayFromZero),
        decimal exact => (long)Math.Round(exact, MidpointRounding.AwayFromZero),
        _ => long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0,
    };

    private static ScreenValidationException Refuse(string message) => Field("action", message);

    private static ScreenValidationException Field(string name, string message) =>
        new(new Dictionary<string, string>(StringComparer.Ordinal) { [name] = message });
}

/// <summary>
/// The cloud's <c>ShiftWindow</c>: which shift a moment belongs to, and when a
/// shift must be closed by. All on the hospital's local clock.
/// </summary>
public sealed record ShiftWindow(int DayStartsAt, int NightStartsAt)
{
    public static ShiftWindow Of(int dayStartsAt, int nightStartsAt) =>
        dayStartsAt == nightStartsAt
            ? new ShiftWindow(8 * 60, 20 * 60)
            : new ShiftWindow(dayStartsAt, nightStartsAt);

    public string TypeAt(DateTime at)
    {
        var minute = (at.Hour * 60) + at.Minute;

        var inDay = DayStartsAt < NightStartsAt
            ? minute >= DayStartsAt && minute < NightStartsAt
            : minute >= DayStartsAt || minute < NightStartsAt;

        return inDay ? "day" : "night";
    }

    /// <summary>A night shift that crosses midnight keeps the date it started.</summary>
    public DateOnly BusinessDate(DateTime at)
    {
        var minute = (at.Hour * 60) + at.Minute;
        var beforeTheDayBegan = TypeAt(at) == "night" && DayStartsAt < NightStartsAt && minute < DayStartsAt;
        var day = DateOnly.FromDateTime(at);

        return beforeTheDayBegan ? day.AddDays(-1) : day;
    }

    public DateTime MustCloseBy(string? businessDate, string? shiftType, string? extendedUntil)
    {
        var date = DateOnly.TryParseExact(businessDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : DateOnly.FromDateTime(DateTime.Today);

        var midnight = date.ToDateTime(TimeOnly.MinValue);
        var end = string.Equals(shiftType, "night", StringComparison.Ordinal)
            ? midnight.AddDays(1).AddMinutes(DayStartsAt)
            : midnight.AddMinutes(NightStartsAt);

        return DateTime.TryParseExact(extendedUntil, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var granted)
               && granted > end
            ? granted
            : end;
    }
}

/// <summary>What one sweep for overdue tills did.</summary>
public sealed record OverdueResult(int Closed, int Skipped, int Failed);

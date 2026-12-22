using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;

namespace Hospital.Screens.Application;

/// <summary>The front-desk and counter screens: queues, today's sales, my till, screening.</summary>
public sealed partial class FactsReader
{
    /// <summary>Every visit status, in the order a patient passes through them.</summary>
    internal static readonly string[] VisitStatuses =
    [
        "registered", "waiting_triage", "waiting_doctor", "in_consultation", "waiting_lab",
        "lab_done", "waiting_payment", "waiting_pharmacy", "closed", "cancelled",
    ];

    // ── Queues — the cloud's GET /visits/queues ──────────────────────────

    /// <remarks>
    /// THE SAME COUNTS AS THE QUEUES TAB, because each tile opens that tab on
    /// its queue: a number here that disagreed with the list it leads to would
    /// send somebody looking for patients who are not there.
    /// </remarks>
    private async Task<Figures> QueuesAsync(Caller caller, Permit permit, CancellationToken cancellationToken)
    {
        var counts = await QueueCountsAsync(cancellationToken).ConfigureAwait(false);
        var links = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var status in counts.Keys)
        {
            links[status] = "queue:" + status;
        }

        return new Figures(counts, NoPeriod, Nothing, links);
    }

    private async Task<Dictionary<string, object?>> QueueCountsAsync(CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(
            "SELECT status, COUNT(*) AS total FROM hms_visits"
            + " WHERE is_voided = 0 AND branch_id = :branch GROUP BY status",
            Bind(),
            cancellationToken).ConfigureAwait(false);

        var counts = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var status in VisitStatuses)
        {
            counts[status] = 0L;
        }

        foreach (var row in rows)
        {
            counts[Convert.ToString(row["status"], CultureInfo.InvariantCulture) ?? ""] = Long(row["total"]);
        }

        return counts;
    }

    // ── Today's sales — the cloud's GET /pos/summary ─────────────────────

    /// <remarks>
    /// PER SHIFT, AS UPSTAIRS: what the caller's open till has taken. With no
    /// till open the cloud refuses with "Open a shift"; here that is said as the
    /// screen's own answer rather than an error box, because it is the ordinary
    /// state of a counter before eight in the morning.
    /// </remarks>
    private async Task<Figures> SalesSummaryAsync(
        ListQuery query,
        Caller caller,
        Permit permit,
        CancellationToken cancellationToken)
    {
        var shift = await OpenShiftAsync(caller, cancellationToken).ConfigureAwait(false);

        if (shift is null)
        {
            return Plain(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["till"] = "No till is open for you. Open one under Billing › My till to see its sales here.",
            });
        }

        var id = Convert.ToString(shift["id"], CultureInfo.InvariantCulture) ?? "";
        var summary = await ShiftSalesAsync(id, cancellationToken).ConfigureAwait(false);

        summary["shiftId"] = id;

        return Plain(summary);
    }

    /// <summary>The caller's own open shift at this branch, newest first, or null.</summary>
    private async Task<Dictionary<string, object?>?> OpenShiftAsync(Caller caller, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(caller.UserId))
        {
            return null;
        }

        var rows = await RowsAsync(
            "SELECT * FROM hms_shifts WHERE user_id = :user AND closed_at IS NULL"
            + " AND is_voided = 0 AND branch_id = :branch"
            + " ORDER BY opened_at DESC, rev DESC, id DESC LIMIT 1",
            Bind(("user", caller.UserId)),
            cancellationToken).ConfigureAwait(false);

        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>The cloud's <c>ShiftRepository::salesSummary</c>: payments and items on one shift.</summary>
    private async Task<Dictionary<string, object?>> ShiftSalesAsync(string shiftId, CancellationToken cancellationToken)
    {
        var parameters = Bind(("shift", shiftId), ("cash", "cash"));

        var money = await RowsAsync(
            "SELECT COUNT(*) AS sales,"
            + " COALESCE(SUM(CASE WHEN method = :cash THEN amount ELSE 0 END), 0) AS cash,"
            + " COALESCE(SUM(CASE WHEN method <> :cash THEN amount ELSE 0 END), 0) AS non_cash"
            + " FROM hms_payments WHERE shift_id = :shift AND is_voided = 0",
            parameters,
            cancellationToken).ConfigureAwait(false);

        var items = await CountAsync(
            "SELECT COALESCE(SUM(bi.quantity), 0) FROM hms_bill_items bi"
            + " INNER JOIN hms_bills b ON b.id = bi.bill_id"
            + " WHERE b.shift_id = :shift AND bi.is_voided = 0 AND b.is_voided = 0",
            parameters,
            cancellationToken).ConfigureAwait(false);

        var row = money.Count > 0 ? money[0] : new Dictionary<string, object?>();

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["sales"] = Long(row.GetValueOrDefault("sales")),
            ["cash"] = Long(row.GetValueOrDefault("cash")),
            ["nonCash"] = Long(row.GetValueOrDefault("non_cash")),
            ["items"] = items,
        };
    }

    // ── My till — the cloud's GET /shifts/current ────────────────────────

    private async Task<Figures> TillAsync(Caller caller, CancellationToken cancellationToken)
    {
        var shift = await OpenShiftAsync(caller, cancellationToken).ConfigureAwait(false);

        // THE CLOUD ANSWERS A BARE null HERE, which its console draws as an
        // empty screen. Said in words instead, because "Nothing recorded" over
        // a till reads as a till that took nothing.
        if (shift is null)
        {
            var answer = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["till"] = "No till is open for you.",
            };

            // THE COUNT JUST MADE STAYS ON SCREEN. "Close my till" says the
            // reconciliation is on this screen, and with the till closed this is
            // where it is: the caller's most recent closed till, as counted.
            var last = await RowsAsync(
                "SELECT shift_type, business_date, opened_at, closed_at, opening_float,"
                + " expected_cash, counted_cash, difference, close_note"
                + " FROM hms_shifts WHERE user_id = :user AND closed_at IS NOT NULL AND is_voided = 0"
                + " AND branch_id = :branch ORDER BY closed_at DESC, rev DESC LIMIT 1",
                Bind(("user", caller.UserId ?? "")),
                cancellationToken).ConfigureAwait(false);

            if (last.Count > 0)
            {
                answer["lastClosed"] = last[0];
            }

            return Plain(answer);
        }

        var id = Convert.ToString(shift["id"], CultureInfo.InvariantCulture) ?? "";
        var parameters = Bind(("shift", id), ("cash", "cash"));

        var received = await CountAsync(
            "SELECT COALESCE(SUM(amount), 0) FROM hms_payments"
            + " WHERE shift_id = :shift AND is_voided = 0 AND method = :cash",
            parameters,
            cancellationToken).ConfigureAwait(false);

        var paidOut = await CountAsync(
            "SELECT COALESCE(SUM(amount), 0) FROM hms_expenses WHERE paid_from_shift_id = :shift AND is_voided = 0",
            parameters,
            cancellationToken).ConfigureAwait(false);

        var openingFloat = Long(shift.GetValueOrDefault("opening_float"));
        var deadline = await DeadlineAsync(shift, cancellationToken).ConfigureAwait(false);
        var now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;

        return Plain(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["shift"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["shift_type"] = shift.GetValueOrDefault("shift_type"),
                ["business_date"] = shift.GetValueOrDefault("business_date"),
                ["opened_at"] = shift.GetValueOrDefault("opened_at"),
                ["opening_float"] = openingFloat,
            },
            ["reconciliation"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["openingFloat"] = openingFloat,
                ["received"] = received,
                ["paidOut"] = paidOut,
                ["expected"] = Math.Max(0, openingFloat + received - paidOut),
            },
            ["summary"] = await ShiftSalesAsync(id, cancellationToken).ConfigureAwait(false),
            ["mustCloseBy"] = deadline.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ["isOverdue"] = now >= deadline,
            ["minutesLeft"] = (long)Math.Floor((deadline - now).TotalMinutes),
            ["extendedUntil"] = shift.GetValueOrDefault("extended_until"),
        });
    }

    /// <summary>
    /// When this shift must close, in the hospital's local time: the end of its
    /// day or night window, or a later extension.
    /// </summary>
    private async Task<DateTime> DeadlineAsync(Dictionary<string, object?> shift, CancellationToken cancellationToken)
    {
        var day = await ClockSettingAsync("shift.day_start", 8 * 60, cancellationToken).ConfigureAwait(false);
        var night = await ClockSettingAsync("shift.night_start", 20 * 60, cancellationToken).ConfigureAwait(false);

        if (day == night)
        {
            (day, night) = (8 * 60, 20 * 60);
        }

        var business = DateOnly.TryParseExact(
            Convert.ToString(shift.GetValueOrDefault("business_date"), CultureInfo.InvariantCulture),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed)
            ? parsed
            : Today();

        var midnight = business.ToDateTime(TimeOnly.MinValue);
        var end = string.Equals(Convert.ToString(shift.GetValueOrDefault("shift_type"), CultureInfo.InvariantCulture), "night", StringComparison.Ordinal)
            ? midnight.AddDays(1).AddMinutes(day)
            : midnight.AddMinutes(night);

        // AN EXTENSION ONLY EVER MOVES THE DEADLINE LATER.
        if (DateTime.TryParseExact(
                Convert.ToString(shift.GetValueOrDefault("extended_until"), CultureInfo.InvariantCulture),
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var granted)
            && granted > end)
        {
            return granted;
        }

        return end;
    }

    /// <summary>
    /// A clock time setting (<c>HH:MM</c>) in minutes after midnight. The cloud
    /// stores setting values JSON-encoded, so a string arrives in quotes.
    /// </summary>
    private async Task<int> ClockSettingAsync(string key, int fallback, CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(
            "SELECT setting_value FROM hms_settings WHERE setting_key = :key AND is_voided = 0"
            + " AND (branch_id = :branch OR branch_id IS NULL)"
            + " ORDER BY CASE WHEN branch_id IS NULL THEN 1 ELSE 0 END LIMIT 1",
            Bind(("key", key)),
            cancellationToken).ConfigureAwait(false);

        var raw = rows.Count > 0 ? Convert.ToString(rows[0]["setting_value"], CultureInfo.InvariantCulture) : null;
        var text = raw?.Trim().Trim('"');

        return TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? (at.Hour * 60) + at.Minute
            : fallback;
    }

    // ── Screening — the cloud's GET /screenings/summary ──────────────────

    private static readonly string[] ScreeningTypes = ["tb", "nutrition", "hiv", "anc", "other"];

    private async Task<Figures> ScreeningsAsync(ListQuery query, CancellationToken cancellationToken)
    {
        var type = string.IsNullOrWhiteSpace(query.Q) ? "tb" : query.Q.Trim().ToLowerInvariant();

        if (!ScreeningTypes.Contains(type, StringComparer.Ordinal))
        {
            throw Refuse("screening_type", "Choose one of: " + string.Join(", ", ScreeningTypes) + ".");
        }

        var today = Today();
        var from = Day(query.From, "from", today.AddMonths(-1));
        var to = Day(query.To, "to", today);

        var rows = await RowsAsync(
            "SELECT outcome, COUNT(*) AS n FROM hms_screenings"
            + " WHERE is_voided = 0 AND branch_id = :branch AND screening_type = :type"
            + " AND screened_at >= :from AND screened_at < :to"
            + " GROUP BY outcome ORDER BY n DESC, outcome ASC",
            Bind(("type", type), ("from", StartOf(from)), ("to", EndOf(to))),
            cancellationToken).ConfigureAwait(false);

        var outcomes = rows
            .Select(row => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["outcome"] = row["outcome"],
                ["count"] = Long(row["n"]),
            })
            .ToList();

        return Over(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["screeningType"] = type,
            ["total"] = rows.Sum(row => Long(row["n"])),
            ["outcomes"] = outcomes,
        }, from, to);
    }
}

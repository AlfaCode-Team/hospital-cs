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

/// <summary>The dashboard and the report catalogue.</summary>
public sealed partial class FactsReader
{
    // â”€â”€ Dashboard â€” the cloud's GET /dashboard â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    /// <remarks>
    /// <para>
    /// SHAPED BY ROLE, AS UPSTAIRS. Everybody who may open it gets today's
    /// takings and the shift of the day; a person whose <c>reports</c> scope
    /// reaches the branch also gets the month, the debt, the queues and the
    /// rest; a cashier or pharmacist (own-shift scope) sees only the money they
    /// took themselves. The console draws whatever keys arrive, so the
    /// permission logic lives here and nowhere else.
    /// </para>
    /// <para>
    /// THE MONTH'S EXPENSES RUN TO THE CHOSEN DAY. The cloud's profitSummary
    /// compares <c>spent_on &lt;=</c> the day AFTER it, so an expense dated
    /// tomorrow lands in today's month figure; that is a bug upstairs and is
    /// not copied here.
    /// </para>
    /// </remarks>
    private async Task<Figures> DashboardAsync(ListQuery query, Caller caller, Permit permit, CancellationToken cancellationToken)
    {
        var date = Day(query.Date, "date", Today());
        var dayStart = StartOf(date);
        var dayEnd = EndOf(date);
        var monthFirst = new DateOnly(date.Year, date.Month, 1);
        var monthStart = StartOf(monthFirst);
        var branchWide = Scope.Reaches(permit.GrantFor("reports").Scope, Scope.Branch);
        var roles = caller.Roles.Where(Role.Exists).OrderBy(role => role, StringComparer.Ordinal).ToList();
        var shift = await OpenShiftAsync(caller, cancellationToken).ConfigureAwait(false);
        var shiftId = shift is null ? null : Convert.ToString(shift["id"], CultureInfo.InvariantCulture);

        var facts = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["date"] = Text(date),
            ["roles"] = roles.Cast<object?>().ToList(),
            ["today"] = await CashByCategoryAsync(
                dayStart,
                dayEnd,
                branchWide ? null : caller.UserId,
                branchWide ? null : shiftId,
                cancellationToken).ConfigureAwait(false),
        };

        if (shiftId is not null)
        {
            var cashParameters = Bind(("shift", shiftId), ("cash", "cash"));

            facts["shift"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = shiftId,
                ["summary"] = await ShiftSalesAsync(shiftId, cancellationToken).ConfigureAwait(false),
                ["cash"] = await CountAsync(
                    "SELECT COALESCE(SUM(amount), 0) FROM hms_payments"
                    + " WHERE shift_id = :shift AND is_voided = 0 AND method = :cash",
                    cashParameters,
                    cancellationToken).ConfigureAwait(false),
                ["paidOut"] = await CountAsync(
                    "SELECT COALESCE(SUM(amount), 0) FROM hms_expenses WHERE paid_from_shift_id = :shift AND is_voided = 0",
                    cashParameters,
                    cancellationToken).ConfigureAwait(false),
            };
        }

        if (branchWide)
        {
            facts["month"] = await ProfitAsync(monthFirst, date, monthStart, dayEnd, cancellationToken).ConfigureAwait(false);
            facts["debt"] = await DebtAsync(cancellationToken).ConfigureAwait(false);
            facts["topMedicines"] = await TopMedicinesAsync(monthStart, dayEnd, cancellationToken).ConfigureAwait(false);
            facts["lowStock"] = await LowStockAsync(cancellationToken).ConfigureAwait(false);
            facts["patientsSeen"] = await CountAsync(
                "SELECT COUNT(*) FROM hms_visits WHERE is_voided = 0 AND branch_id = :branch"
                + " AND created_at >= :from AND created_at < :to",
                Bind(("from", dayStart), ("to", dayEnd)),
                cancellationToken).ConfigureAwait(false);
            facts["queues"] = await QueueCountsAsync(cancellationToken).ConfigureAwait(false);
            facts["staffOnShift"] = await CountAsync(
                "SELECT COUNT(DISTINCT s.user_id) FROM hms_sessions s INNER JOIN hms_users u ON u.id = s.user_id"
                + " WHERE s.ended_at IS NULL AND s.expires_at > :now AND s.is_voided = 0 AND u.branch_id = :branch",
                Bind(("now", LocalStore.Stamp(_time.GetUtcNow()))),
                cancellationToken).ConfigureAwait(false);
            facts["openShifts"] = (await RowsAsync(
                "SELECT u.full_name AS user_name, s.shift_type, s.business_date, s.opened_at, s.opening_float"
                + " FROM hms_shifts s INNER JOIN hms_users u ON u.id = s.user_id"
                + " WHERE s.is_voided = 0 AND s.branch_id = :branch AND s.closed_at IS NULL"
                + " ORDER BY s.opened_at DESC, s.rev DESC, s.id DESC LIMIT 20",
                Bind(),
                cancellationToken).ConfigureAwait(false)).Cast<object?>().ToList();
        }

        if (caller.Roles.Contains(Role.Doctor, StringComparer.Ordinal))
        {
            facts["doctor"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["waiting_for_a_doctor"] = await VisitQueueAsync("waiting_doctor", cancellationToken).ConfigureAwait(false),
                ["results_back_from_the_lab"] = await VisitQueueAsync("lab_done", cancellationToken).ConfigureAwait(false),
            };
        }

        if (caller.Roles.Contains(Role.Lab, StringComparer.Ordinal))
        {
            facts["lab"] = await LabPanelAsync(dayStart, dayEnd, cancellationToken).ConfigureAwait(false);
        }

        if (caller.Roles.Contains(Role.Pharmacy, StringComparer.Ordinal))
        {
            facts["pharmacy"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["prescriptionsWaiting"] = await CountAsync(
                    "SELECT COUNT(*) FROM hms_prescriptions WHERE is_voided = 0 AND branch_id = :branch AND status = 'pending'",
                    Bind(),
                    cancellationToken).ConfigureAwait(false),
                ["lowStock"] = await LowStockAsync(cancellationToken).ConfigureAwait(false),
            };
        }

        facts["shiftNow"] = await ShiftNowAsync(cancellationToken).ConfigureAwait(false);

        return On(facts, date);
    }

    /// <summary>
    /// The cloud's <c>cashByCategory</c>: money taken in a window, and how it
    /// splits across services, lab tests, procedures and medicines in
    /// proportion to what each paid bill charged for them.
    /// </summary>
    private async Task<Dictionary<string, object?>> CashByCategoryAsync(
        string from,
        string to,
        string? userId,
        string? shiftId,
        CancellationToken cancellationToken)
    {
        var where = " p.is_voided = 0 AND p.branch_id = :branch AND p.paid_at >= :from AND p.paid_at < :to";
        var parameters = Bind(("from", from), ("to", to));

        if (shiftId is not null)
        {
            where += " AND p.shift_id = :shift";
            parameters["shift"] = shiftId;
        }

        if (userId is not null)
        {
            where += " AND p.received_by = :user";
            parameters["user"] = userId;
        }

        var paid = await RowsAsync(
            "SELECT p.bill_id, COUNT(*) AS payments, COALESCE(SUM(p.amount), 0) AS amount"
            + " FROM hms_payments p WHERE" + where + " GROUP BY p.bill_id",
            parameters,
            cancellationToken).ConfigureAwait(false);

        string[] order = ["service", "lab_test", "procedure", "medicine"];
        var totals = order.ToDictionary(type => type, _ => 0L, StringComparer.Ordinal);
        long total = 0;
        long payments = 0;

        if (paid.Count > 0)
        {
            var charged = await RowsAsync(
                "SELECT bill_id, item_type, COALESCE(SUM(line_total), 0) AS charged FROM hms_bill_items"
                + " WHERE is_voided = 0 AND bill_id IN (SELECT DISTINCT p.bill_id FROM hms_payments p WHERE" + where + ")"
                + " GROUP BY bill_id, item_type",
                parameters,
                cancellationToken).ConfigureAwait(false);

            var byBill = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);

            foreach (var row in charged)
            {
                var bill = Convert.ToString(row["bill_id"], CultureInfo.InvariantCulture) ?? "";
                var type = Convert.ToString(row["item_type"], CultureInfo.InvariantCulture) ?? "";

                if (!totals.ContainsKey(type))
                {
                    continue;
                }

                if (!byBill.TryGetValue(bill, out var lines))
                {
                    lines = order.ToDictionary(t => t, _ => 0L, StringComparer.Ordinal);
                    byBill[bill] = lines;
                }

                lines[type] += Long(row["charged"]);
            }

            foreach (var row in paid)
            {
                var cash = Long(row["amount"]);
                total += cash;
                payments += Long(row["payments"]);

                if (!byBill.TryGetValue(Convert.ToString(row["bill_id"], CultureInfo.InvariantCulture) ?? "", out var lines))
                {
                    continue;
                }

                var billCharged = lines.Values.Sum();

                if (billCharged <= 0)
                {
                    continue;
                }

                // INTEGER SHARES, THE REMAINDER TO THE LAST LINE, as the cloud
                // does â€” so the categories always add up to what was taken.
                var covered = Math.Min(cash, billCharged);
                long allocated = 0;
                string? last = null;

                foreach (var type in order)
                {
                    if (lines[type] <= 0)
                    {
                        continue;
                    }

                    var share = lines[type] * covered / billCharged;
                    totals[type] += share;
                    allocated += share;
                    last = type;
                }

                if (last is not null)
                {
                    totals[last] += covered - allocated;
                }
            }
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["total"] = total,
            ["payments"] = payments,
            ["byCategory"] = order.ToDictionary(type => type, type => (object?)totals[type], StringComparer.Ordinal),
        };
    }

    private async Task<Dictionary<string, object?>> ProfitAsync(
        DateOnly firstDay,
        DateOnly lastDay,
        string from,
        string to,
        CancellationToken cancellationToken)
    {
        var cash = await CashByCategoryAsync(from, to, null, null, cancellationToken).ConfigureAwait(false);

        var expenses = await CountAsync(
            "SELECT COALESCE(SUM(amount), 0) FROM hms_expenses WHERE is_voided = 0 AND branch_id = :branch"
            + " AND spent_on >= :first AND spent_on <= :last",
            Bind(("first", Text(firstDay)), ("last", Text(lastDay))),
            cancellationToken).ConfigureAwait(false);

        var margin = await RowsAsync(
            "SELECT COALESCE(SUM(bi.line_total), 0) AS revenue, COALESCE(SUM(bi.unit_cost * bi.quantity), 0) AS cost"
            + " FROM hms_bill_items bi INNER JOIN hms_bills b ON b.id = bi.bill_id"
            + " WHERE bi.is_voided = 0 AND bi.branch_id = :branch AND bi.item_type = 'medicine' AND b.is_voided = 0"
            + " AND b.created_at >= :from AND b.created_at < :to",
            Bind(("from", from), ("to", to)),
            cancellationToken).ConfigureAwait(false);

        var revenue = (long)cash["total"]!;
        var sales = margin.Count > 0 ? Long(margin[0]["revenue"]) : 0;
        var cost = margin.Count > 0 ? Long(margin[0]["cost"]) : 0;

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["revenue"] = revenue,
            ["expenses"] = expenses,
            ["profit"] = revenue - expenses,
            ["byCategory"] = cash["byCategory"],
            ["medicineSales"] = sales,
            ["medicineCost"] = cost,
            ["medicineMargin"] = sales - cost,
        };
    }

    private async Task<Dictionary<string, object?>> DebtAsync(CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(
            "SELECT COUNT(*) AS bills, COALESCE(SUM(balance), 0) AS total FROM hms_bills"
            + " WHERE is_voided = 0 AND branch_id = :branch AND status IN ('open', 'partial') AND balance > 0",
            Bind(),
            cancellationToken).ConfigureAwait(false);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["bills"] = rows.Count > 0 ? Long(rows[0]["bills"]) : 0L,
            ["total"] = rows.Count > 0 ? Long(rows[0]["total"]) : 0L,
        };
    }

    private async Task<List<object?>> TopMedicinesAsync(string from, string to, CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(
            "SELECT bi.description AS name, SUM(bi.quantity) AS quantity, SUM(bi.line_total) AS revenue"
            + " FROM hms_bill_items bi INNER JOIN hms_bills b ON b.id = bi.bill_id"
            + " WHERE bi.is_voided = 0 AND bi.branch_id = :branch AND bi.item_type = 'medicine' AND b.is_voided = 0"
            + " AND b.created_at >= :from AND b.created_at < :to"
            + " GROUP BY bi.description ORDER BY quantity DESC, name ASC LIMIT 10",
            Bind(("from", from), ("to", to)),
            cancellationToken).ConfigureAwait(false);

        foreach (var row in rows)
        {
            row["quantity"] = Long(row["quantity"]);
            row["revenue"] = Long(row["revenue"]);
        }

        return rows.Cast<object?>().ToList();
    }

    /// <summary>Medicines at or below their reorder level, counted from this branch's stock movements.</summary>
    private Task<long> LowStockAsync(CancellationToken cancellationToken) =>
        CountAsync(
            "SELECT COUNT(*) FROM ("
            + " SELECT m.id, m.reorder_level, COALESCE(SUM(CASE"
            + "   WHEN sm.movement_type = 'sale' THEN -1 * ABS(sm.quantity)"
            + "   WHEN sm.movement_type = 'adjust' THEN sm.quantity"
            + "   WHEN sm.movement_type IS NULL THEN 0"
            + "   ELSE ABS(sm.quantity) END), 0) AS on_hand"
            + " FROM hms_medicines m"
            + " LEFT JOIN hms_stock_movements sm ON sm.medicine_id = m.id AND sm.is_voided = 0 AND sm.branch_id = :branch"
            + " WHERE m.is_voided = 0 AND m.branch_id = :branch"
            + " GROUP BY m.id, m.reorder_level) x"
            + " WHERE x.reorder_level > 0 AND x.on_hand <= x.reorder_level",
            Bind(),
            cancellationToken);

    private async Task<List<object?>> VisitQueueAsync(string status, CancellationToken cancellationToken) =>
        (await RowsAsync(
            "SELECT v.visit_no, p.patient_no, p.full_name AS patient_name, v.complaint, v.created_at"
            + " FROM hms_visits v INNER JOIN hms_patients p ON p.id = v.patient_id"
            + " WHERE v.is_voided = 0 AND v.branch_id = :branch AND v.status = :status"
            + " ORDER BY v.created_at ASC, v.rev ASC, v.id ASC LIMIT 50",
            Bind(("status", status)),
            cancellationToken).ConfigureAwait(false)).Cast<object?>().ToList();

    private async Task<Dictionary<string, object?>> LabPanelAsync(string from, string to, CancellationToken cancellationToken)
    {
        var window = Bind(("from", from), ("to", to));

        var pending = await CountAsync(
            "SELECT COUNT(*) FROM hms_lab_orders WHERE is_voided = 0 AND branch_id = :branch"
            + " AND status IN ('ordered', 'collected')",
            Bind(),
            cancellationToken).ConfigureAwait(false);

        var byTest = await RowsAsync(
            "SELECT test_name AS test, COUNT(*) AS total FROM hms_lab_orders"
            + " WHERE is_voided = 0 AND branch_id = :branch AND status = 'done'"
            + " AND completed_at >= :from AND completed_at < :to"
            + " GROUP BY test_name ORDER BY total DESC, test_name ASC",
            window,
            cancellationToken).ConfigureAwait(false);

        var byTechnician = await RowsAsync(
            "SELECT COALESCE(u.full_name, 'Unknown') AS name, COUNT(*) AS total"
            + " FROM hms_lab_orders o LEFT JOIN hms_users u ON u.id = o.completed_by"
            + " WHERE o.is_voided = 0 AND o.branch_id = :branch AND o.status = 'done'"
            + " AND o.completed_at >= :from AND o.completed_at < :to"
            + " GROUP BY o.completed_by, u.full_name ORDER BY total DESC",
            window,
            cancellationToken).ConfigureAwait(false);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["pending"] = pending,
            ["completedToday"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["byTest"] = byTest.Cast<object?>().ToList(),
                ["byTechnician"] = byTechnician.Cast<object?>().ToList(),
            },
        };
    }

    /// <summary>Whether it is the day or the night shift now, and the business day it belongs to.</summary>
    private async Task<Dictionary<string, object?>> ShiftNowAsync(CancellationToken cancellationToken)
    {
        var day = await ClockSettingAsync("shift.day_start", 8 * 60, cancellationToken).ConfigureAwait(false);
        var night = await ClockSettingAsync("shift.night_start", 20 * 60, cancellationToken).ConfigureAwait(false);

        if (day == night)
        {
            (day, night) = (8 * 60, 20 * 60);
        }

        var now = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime;
        var minute = (now.Hour * 60) + now.Minute;
        var inDay = day < night ? minute >= day && minute < night : minute >= day || minute < night;
        var business = DateOnly.FromDateTime(now);

        if (!inDay && day < night && minute < day)
        {
            business = business.AddDays(-1);
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = inDay ? "day" : "night",
            ["businessDate"] = Text(business),
        };
    }

    // â”€â”€ Reports â€” the cloud's GET /reports â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    /// <remarks>
    /// THE CLOUD'S EIGHTEEN REPORTS, NAMED. The cloud answers bare names here,
    /// which its own Reports screen cannot draw (it expects a label and a
    /// description and so says "No reports are available to you"). The words
    /// below are written from what each report computes. Running one needs the
    /// cloud's report engine, which this node does not carry, and the screen
    /// says so rather than offering rows that open onto an error.
    /// </remarks>
    private static Figures Reports() =>
        Plain(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["note"] = "These reports are run from the hospital's cloud console. This branch node lists them; it does not run them.",
            ["reports"] = ReportCatalogue
                .Select(report => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["report"] = report.Label,
                    ["what_it_shows"] = report.Description,
                })
                .ToList(),
        });

    internal static readonly (string Name, string Label, string Description)[] ReportCatalogue =
    [
        ("sales_summary", "Sales summary", "Daily and shift sales: cash received by category."),
        ("medicine_sales", "Medicine sales", "Items sold, quantities and revenue per medicine."),
        ("stock_status", "Stock status", "Quantity on hand, stock value and low stock."),
        ("cash_reconciliation", "Cash reconciliation", "Expected against counted cash, per shift."),
        ("debtors", "Debtors", "Patients with balances, and how old the debt is."),
        ("expenditure", "Expenditure", "Expenses by category and date."),
        ("profit_summary", "Profit summary", "Revenue minus expenses, with the medicine margin."),
        ("patient_statistics", "Patient statistics", "New patients, visits by type and visits per doctor."),
        ("lab_statistics", "Lab statistics", "Tests done per test and per technician."),
        ("user_activity", "User activity", "Sales and records per user and per shift."),
        ("ward_occupancy", "Ward occupancy", "Beds occupied, overall and per ward."),
        ("admissions", "Admissions", "Admissions in the period, by outcome, with bed-days."),
        ("claims_summary", "Claims summary", "Claims raised, claimed against approved, and the shortfall."),
        ("payer_balances", "Payer balances", "What each insurer or scheme owes."),
        ("purchase_orders", "Purchase orders", "Outstanding orders and the money committed."),
        ("expiring_stock", "Expiring stock", "Batches expiring within 90 days, valued at cost."),
        ("appointment_attendance", "Appointment attendance", "Appointments by status, and the no-show rate."),
        ("assets_due", "Equipment due for service", "Equipment due for service within 30 days."),
    ];
}

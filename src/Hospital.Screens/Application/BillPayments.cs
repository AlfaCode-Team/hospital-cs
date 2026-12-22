using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Application;

/// <summary>
/// The cloud's rules for money taken against a bill, and the bill's totals after it.
/// </summary>
/// <remarks>
/// <para>
/// A PORT OF <c>BillingService::pay</c> AND <c>BillingRepository::recalculate</c>.
/// The declarative writer inserted the payment row and stopped there, so a bill
/// paid at a branch still read "Paid 0, Balance 12,000, open" — and the next
/// cashier could take the same money again. The payment row also lacked who
/// took it and the change given, which the dashboard's per-cashier figures and
/// the receipt both read.
/// </para>
/// </remarks>
public static class BillPayments
{
    /// <summary>
    /// The cloud's checks before money is taken, and the columns it fills.
    /// </summary>
    public static async Task<Dictionary<string, object?>> CheckAsync(
        IDatabasePort db,
        string branchId,
        string billId,
        IReadOnlyDictionary<string, object?> values,
        string? userId,
        CancellationToken cancellationToken)
    {
        var bill = await db.QueryOneAsync(
                "SELECT status, balance, is_voided FROM hms_bills WHERE id = :id AND branch_id = :branch",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = billId, ["branch"] = branchId },
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new KeyNotFoundException("that bill is not on this node.");

        if (Whole(bill["is_voided"]) != 0 || string.Equals(Text(bill["status"]), "voided", StringComparison.Ordinal))
        {
            throw Refuse("action", "That bill has been voided. Nothing can be paid against it.");
        }

        var amount = Amount(values, "amount") ?? 0;

        if (amount < 1)
        {
            throw Refuse("amount", "Enter an amount above zero.");
        }

        var balance = await BalanceAsync(db, billId, cancellationToken).ConfigureAwait(false);

        if (balance <= 0)
        {
            throw Refuse("action", "That bill is already settled.");
        }

        if (amount > balance)
        {
            throw Refuse("amount", string.Format(
                CultureInfo.InvariantCulture,
                "That is more than the {0:N0} still owed. Enter what is being paid; the change is worked out from the cash handed over.",
                balance));
        }

        var tendered = Amount(values, "tendered") ?? amount;

        if (tendered < amount)
        {
            throw Refuse("tendered", "The cash handed over is less than the amount being paid.");
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["amount"] = amount,
            ["tendered"] = tendered,
            ["change_given"] = tendered - amount,
            ["received_by"] = userId,
            ["method"] = "cash",
        };
    }

    /// <summary>
    /// The bill's total, paid, balance and status, worked out again from its
    /// live lines and payments — the cloud's <c>recalculate</c>, stamped so the
    /// change is pushed up with the payment.
    /// </summary>
    public static async Task RecalculateAsync(
        IDatabasePort db,
        string branchId,
        string billId,
        WriteStamp stamp,
        CancellationToken cancellationToken)
    {
        var total = Whole(await db.ScalarAsync<object?>(
                "SELECT COALESCE(SUM(line_total), 0) FROM hms_bill_items WHERE bill_id = :id AND is_voided = 0",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = billId },
                cancellationToken)
            .ConfigureAwait(false));

        var paid = Whole(await db.ScalarAsync<object?>(
                "SELECT COALESCE(SUM(amount), 0) FROM hms_payments WHERE bill_id = :id AND is_voided = 0",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = billId },
                cancellationToken)
            .ConfigureAwait(false));

        var row = stamp.UpdateColumns();
        row["total"] = total;
        row["paid"] = paid;
        row["balance"] = total > paid ? total - paid : 0;
        row["status"] = total <= paid ? "cleared" : paid == 0 ? "open" : "partial";
        row["id"] = billId;
        row["branch"] = branchId;

        await db.ExecuteAsync(
                "UPDATE hms_bills SET rev = :rev, device_id = :device_id, updated_at = :updated_at,"
                + " updated_by = :updated_by, total = :total, paid = :paid, balance = :balance, status = :status"
                + " WHERE id = :id AND branch_id = :branch AND is_voided = 0",
                row,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The bill a payment belongs to, for recalculating after a void.</summary>
    public static async Task<string?> BillOfAsync(IDatabasePort db, string paymentId, CancellationToken cancellationToken) =>
        Text(await db.ScalarAsync<object?>(
                "SELECT bill_id FROM hms_payments WHERE id = :id",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = paymentId },
                cancellationToken)
            .ConfigureAwait(false));

    /// <summary>What is still owed, from the lines and payments rather than the stored figure.</summary>
    private static async Task<long> BalanceAsync(IDatabasePort db, string billId, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = billId };

        var total = Whole(await db.ScalarAsync<object?>(
                "SELECT COALESCE(SUM(line_total), 0) FROM hms_bill_items WHERE bill_id = :id AND is_voided = 0",
                parameters,
                cancellationToken)
            .ConfigureAwait(false));

        var paid = Whole(await db.ScalarAsync<object?>(
                "SELECT COALESCE(SUM(amount), 0) FROM hms_payments WHERE bill_id = :id AND is_voided = 0",
                parameters,
                cancellationToken)
            .ConfigureAwait(false));

        return total - paid;
    }

    private static long? Amount(IReadOnlyDictionary<string, object?> values, string name)
    {
        if (!values.TryGetValue(name, out var value) || value is null)
        {
            return null;
        }

        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim().Replace(",", "", StringComparison.Ordinal);

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? (long)Math.Round(parsed, MidpointRounding.AwayFromZero)
            : throw Refuse(name, "Enter an amount in figures, such as 50000.");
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

    private static string? Text(object? value) =>
        value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);

    private static ScreenValidationException Refuse(string field, string message) =>
        new(new Dictionary<string, string>(StringComparer.Ordinal) { [field] = message });
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Clinical.Api.Contracts;

namespace Hospital.Clinical.Infrastructure.Persistence;

/// <summary>
/// The records behind a receipt, an invoice, a prescription and a shift summary.
/// </summary>
/// <remarks>
/// <para>
/// A READER AND NOTHING ELSE. Every one of these documents is printed from rows
/// this branch already holds — raised here, or synced down from the cloud — and
/// none of the four writes anything. The write that a print DOES make is the
/// print log, and that belongs to <see cref="PrintLogRepository"/>.
/// </para>
/// <para>
/// ONE READ PER DOCUMENT, ASSEMBLED BEFORE ANYTHING IS DRAWN. The cloud's
/// builder is handed a finished <c>$assembled</c> array for the same reason: a
/// layout that queried as it drew could print a list of lines and then a total
/// that no longer matched them.
/// </para>
/// <para>
/// VOIDED ROWS ARE INVISIBLE HERE, except where they are the point. A voided
/// bill line is a line somebody took off the bill, and printing it would put a
/// charge in a patient's hand that the hospital has withdrawn.
/// </para>
/// </remarks>
public sealed class DocumentRepository
{
    private readonly IDatabasePort _db;

    public DocumentRepository(IDatabasePort db) => _db = db ?? throw new ArgumentNullException(nameof(db));

    /// <summary>A bill, its live lines, and the patient's number through the visit.</summary>
    public async Task<BillDocument?> BillAsync(string billId, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            """
            SELECT b.id, b.bill_no, b.patient_name, b.total, b.paid, b.balance, b.status, b.created_at,
                   v.visit_no AS visit_no,
                   p.patient_no AS patient_no
              FROM hms_bills AS b
              LEFT JOIN hms_visits AS v ON v.id = b.visit_id
              LEFT JOIN hms_patients AS p ON p.id = b.patient_id
             WHERE b.id = :id AND b.is_voided = 0
            """,
            new Dictionary<string, object?>(1) { ["id"] = billId },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : await WithLinesAsync(row, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A payment and the bill it was taken against.</summary>
    public async Task<PaymentDocument?> PaymentAsync(
        string paymentId,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            """
            SELECT id, receipt_no, bill_id, amount, method, tendered, change_given, paid_at
              FROM hms_payments
             WHERE id = :id AND is_voided = 0
            """,
            new Dictionary<string, object?>(1) { ["id"] = paymentId },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var bill = await BillAsync(Text(row, "bill_id"), cancellationToken).ConfigureAwait(false);

        if (bill is null)
        {
            // THE BILL IS THE RECEIPT'S SUBJECT, not a decoration on it: the
            // total, the balance and every line come from it. A receipt drawn
            // without one would say a patient paid 30,000 towards nothing.
            return null;
        }

        return new PaymentDocument
        {
            Id = Text(row, "id"),
            ReceiptNo = Text(row, "receipt_no"),
            Amount = Whole(row, "amount"),
            Method = Text(row, "method"),
            Tendered = Maybe(row, "tendered"),
            ChangeGiven = Maybe(row, "change_given"),
            PaidAt = Text(row, "paid_at"),
            Bill = bill,
        };
    }

    /// <summary>A prescription, its medicines, and the doctor who wrote it.</summary>
    public async Task<PrescriptionDocument?> PrescriptionAsync(
        string prescriptionId,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            """
            SELECT r.id, r.prescribed_at,
                   p.full_name AS patient_name,
                   p.patient_no AS patient_no,
                   u.full_name AS doctor
              FROM hms_prescriptions AS r
              LEFT JOIN hms_patients AS p ON p.id = r.patient_id
              LEFT JOIN hms_users AS u ON u.id = r.prescribed_by
             WHERE r.id = :id AND r.is_voided = 0
            """,
            new Dictionary<string, object?>(1) { ["id"] = prescriptionId },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var lines = await _db.QueryAsync(
            """
            SELECT medicine_name, quantity, dose, frequency, duration
              FROM hms_prescription_items
             WHERE prescription_id = :id AND is_voided = 0
             ORDER BY line_no, created_at, id
            """,
            new Dictionary<string, object?>(1) { ["id"] = prescriptionId },
            cancellationToken).ConfigureAwait(false);

        var items = new List<PrescriptionLine>(lines.Count);

        foreach (var line in lines)
        {
            items.Add(new PrescriptionLine
            {
                MedicineName = Text(line, "medicine_name"),
                Quantity = Whole(line, "quantity"),
                Dose = Nullable(line, "dose"),
                Frequency = Nullable(line, "frequency"),
                Duration = Nullable(line, "duration"),
            });
        }

        return new PrescriptionDocument
        {
            Id = Text(row, "id"),
            PatientName = Nullable(row, "patient_name"),
            PatientNo = Nullable(row, "patient_no"),
            PrescribedAt = Text(row, "prescribed_at"),
            Doctor = Nullable(row, "doctor"),
            Items = items,
        };
    }

    /// <summary>
    /// A shift, and what the payments naming it came to.
    /// </summary>
    /// <remarks>
    /// THE COUNT IS OF PAYMENTS THAT NAME THE SHIFT, which on this node is a
    /// smaller set than the cloud would count: a payment taken at this branch
    /// carries no <c>shift_id</c>, because the node has no till lifecycle to
    /// give it one. The figure is therefore honest about what it is — the
    /// payments the cloud attributed — and the summary says so on the paper
    /// rather than quietly reporting a till as empty.
    /// </remarks>
    public async Task<ShiftDocument?> ShiftAsync(string shiftId, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            """
            SELECT s.id, s.shift_type, s.business_date, s.opened_at, s.closed_at,
                   s.opening_float, s.counted_cash, s.expected_cash, s.difference,
                   u.full_name AS cashier
              FROM hms_shifts AS s
              LEFT JOIN hms_users AS u ON u.id = s.user_id
             WHERE s.id = :id AND s.is_voided = 0
            """,
            new Dictionary<string, object?>(1) { ["id"] = shiftId },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var takings = await _db.QueryOneAsync(
            """
            SELECT COUNT(*) AS taken, COALESCE(SUM(amount), 0) AS received
              FROM hms_payments
             WHERE shift_id = :id AND is_voided = 0
            """,
            new Dictionary<string, object?>(1) { ["id"] = shiftId },
            cancellationToken).ConfigureAwait(false);

        return new ShiftDocument
        {
            Id = Text(row, "id"),
            Cashier = Nullable(row, "cashier"),
            ShiftType = Text(row, "shift_type"),
            BusinessDate = Text(row, "business_date"),
            OpenedAt = Text(row, "opened_at"),
            ClosedAt = Nullable(row, "closed_at"),
            OpeningFloat = Whole(row, "opening_float"),
            CountedCash = Maybe(row, "counted_cash"),
            ExpectedCash = Maybe(row, "expected_cash"),
            Difference = Maybe(row, "difference"),
            Payments = takings is null ? 0 : Whole(takings, "taken"),
            Received = takings is null ? 0 : Whole(takings, "received"),
        };
    }

    private async Task<BillDocument> WithLinesAsync(IDataRow row, CancellationToken cancellationToken)
    {
        var id = Text(row, "id");

        var lines = await _db.QueryAsync(
            """
            SELECT description, quantity, line_total
              FROM hms_bill_items
             WHERE bill_id = :id AND is_voided = 0
             ORDER BY line_no, created_at, id
            """,
            new Dictionary<string, object?>(1) { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        var items = new List<BillLine>(lines.Count);

        foreach (var line in lines)
        {
            items.Add(new BillLine
            {
                Description = Text(line, "description"),
                Quantity = Whole(line, "quantity"),
                LineTotal = Whole(line, "line_total"),
            });
        }

        return new BillDocument
        {
            Id = id,
            BillNo = Text(row, "bill_no"),
            PatientName = Nullable(row, "patient_name"),
            PatientNo = Nullable(row, "patient_no"),
            VisitNo = Nullable(row, "visit_no"),
            Total = Whole(row, "total"),
            Paid = Whole(row, "paid"),
            Balance = Whole(row, "balance"),
            Status = Text(row, "status"),
            CreatedAt = Text(row, "created_at"),
            Items = items,
        };
    }

    private static string Text(IDataRow row, string column) => Nullable(row, column) ?? "";

    private static string? Nullable(IDataRow row, string column)
    {
        var value = row[column];

        return value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A whole number out of a column that may not be stored as one.
    /// </summary>
    /// <remarks>
    /// THE SYNC INSERTS THE CLOUD'S JSON, so an integer column can arrive
    /// holding <c>"50000"</c> as text or a double that JSON widened. The same
    /// caution as <c>ConsultationFee.Money</c>, and for the same reason: a cast
    /// that throws here is a receipt that cannot be printed at a till.
    /// </remarks>
    private static int Whole(IDataRow row, string column) => Maybe(row, column) ?? 0;

    private static int? Maybe(IDataRow row, string column)
    {
        var value = row[column];

        return value switch
        {
            null => null,
            int number => number,
            long number => (int)number,
            double number => (int)number,
            decimal number => (int)number,
            bool flag => flag ? 1 : 0,
            string text => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : null,
            _ => null,
        };
    }
}

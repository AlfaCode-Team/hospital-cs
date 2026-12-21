using System.Collections.Generic;

namespace Hospital.Clinical.Api.Contracts;

/// <summary>
/// The records behind the four documents a cashier's screen issues.
/// </summary>
/// <remarks>
/// <para>
/// FLAT RECORDS, ASSEMBLED ONCE, AND READ-ONLY. The cloud passes its builder an
/// <c>$assembled</c> array — the bill, its items, its payments and the visit —
/// because a document has to be rendered from ONE consistent read: a layout that
/// queried as it drew could print a total that no longer matched the lines above
/// it. These are that array, typed.
/// </para>
/// <para>
/// MONEY IS AN <see langword="int"/> OF MINOR UNITS, everywhere, as it is in the
/// schema and on the cloud. Nothing here is ever a decimal: a shilling that
/// becomes 0.1 + 0.2 on a receipt is a receipt a patient disputes.
/// </para>
/// </remarks>
public sealed record BillDocument
{
    public string Id { get; init; } = "";

    public string BillNo { get; init; } = "";

    public string? PatientName { get; init; }

    /// <summary>The number the patient carries, reached through the visit.</summary>
    public string? PatientNo { get; init; }

    public string? VisitNo { get; init; }

    public int Total { get; init; }

    public int Paid { get; init; }

    public int Balance { get; init; }

    public string Status { get; init; } = "";

    public string CreatedAt { get; init; } = "";

    public IReadOnlyList<BillLine> Items { get; init; } = [];
}

/// <summary>One line of a bill, as it is printed.</summary>
public sealed record BillLine
{
    public string Description { get; init; } = "";

    public int Quantity { get; init; } = 1;

    public int LineTotal { get; init; }
}

/// <summary>A payment, and the bill it was taken against.</summary>
public sealed record PaymentDocument
{
    public string Id { get; init; } = "";

    public string ReceiptNo { get; init; } = "";

    public int Amount { get; init; }

    public string Method { get; init; } = "";

    /// <summary>Null for anything but cash — there is no change from a transfer.</summary>
    public int? Tendered { get; init; }

    public int? ChangeGiven { get; init; }

    public string PaidAt { get; init; } = "";

    public required BillDocument Bill { get; init; }
}

/// <summary>A prescription and the medicines on it.</summary>
public sealed record PrescriptionDocument
{
    public string Id { get; init; } = "";

    public string? PatientName { get; init; }

    public string? PatientNo { get; init; }

    public string PrescribedAt { get; init; } = "";

    public string? Doctor { get; init; }

    public IReadOnlyList<PrescriptionLine> Items { get; init; } = [];
}

/// <summary>One medicine on a prescription.</summary>
public sealed record PrescriptionLine
{
    public string MedicineName { get; init; } = "";

    public int Quantity { get; init; }

    public string? Dose { get; init; }

    public string? Frequency { get; init; }

    public string? Duration { get; init; }
}

/// <summary>
/// A till's shift, as the branch holds it.
/// </summary>
/// <remarks>
/// <para>
/// REPRINTED, NOT RECONCILED. This node has no till lifecycle — it cannot open,
/// close or extend a shift, and <c>ActionPlanner.Policy</c> refuses all three —
/// so every figure below is one the CLOUD worked out and synced down. The node
/// lays them out again on its own printer, which is what a cashier standing at
/// the drawer actually needs and is also the honest limit of what it knows.
/// </para>
/// <para>
/// <see cref="CountedCash"/> is null on a shift that is still open, and the
/// summary then prints what is expected and stops. A counted figure invented
/// here would be a till reconciled by a machine that never saw the money.
/// </para>
/// </remarks>
public sealed record ShiftDocument
{
    public string Id { get; init; } = "";

    public string? Cashier { get; init; }

    public string ShiftType { get; init; } = "";

    public string BusinessDate { get; init; } = "";

    public string OpenedAt { get; init; } = "";

    public string? ClosedAt { get; init; }

    public int OpeningFloat { get; init; }

    public int? CountedCash { get; init; }

    public int? ExpectedCash { get; init; }

    public int? Difference { get; init; }

    /// <summary>How many payments name this shift, and what they came to.</summary>
    public int Payments { get; init; }

    public int Received { get; init; }
}

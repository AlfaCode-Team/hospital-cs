using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Api.Contracts;

/// <summary>
/// What a desk prints, and the record that it did.
/// </summary>
/// <remarks>
/// <para>
/// THE NODE PRINTS THE PAPER NOW, NOT THE BROWSER. This interface used to return
/// a patient and a visit for the console to lay out in HTML and hand to
/// <c>window.print()</c>, because that needed no driver on any workstation. It
/// also could not reach a thermal printer, could not avoid a print dialog per
/// patient, could not cut a roll or kick a cash drawer, and could never say
/// which printer a document went to — which is why <c>hms_print_log.printer</c>
/// was written as a hard-coded null and why PRN-5 and PRN-6 are unimplemented on
/// the cloud.
/// </para>
/// <para>
/// This node runs on the hospital's own LAN, next to the hardware. So it lays
/// the document out, sends the bytes itself, and returns what came of it. The
/// console still gets <see cref="PrintedDocumentDto.Lines"/> — but as a PREVIEW
/// of what the paper says and as the fallback for a branch that has not set a
/// printer up yet, not as the layout.
/// </para>
/// <para>
/// WHAT THE SERVER OWNS IS STILL THE RECORD. PRN-4 is "every print is logged"
/// and "reprints are labelled DUPLICATE": the count of prior prints IS the
/// duplicate flag, so a reprint cannot be passed off as a first print by
/// reloading the page. The client is what somebody would reload.
/// </para>
/// </remarks>
public interface IPrintService
{
    /// <summary>A patient's card — the number they bring back next time.</summary>
    Task<PrintedDocumentDto> CardAsync(
        string patientId, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>A visit slip — where this patient is going, and what they wait for.</summary>
    Task<PrintedDocumentDto> SlipAsync(
        string visitId, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// A receipt for one payment.
    /// </summary>
    /// <remarks>
    /// KEYED ON THE PAYMENT, NOT THE BILL — a part-paid bill has one receipt per
    /// payment, each with its own copy count. See <c>PrintService.ReceiptAsync</c>.
    /// </remarks>
    Task<PrintedDocumentDto> ReceiptAsync(
        string paymentId, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>An invoice for a bill — what is owed, before anything is paid.</summary>
    Task<PrintedDocumentDto> InvoiceAsync(
        string billId, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>A prescription slip, for the patient to carry to the pharmacy.</summary>
    Task<PrintedDocumentDto> PrescriptionAsync(
        string prescriptionId, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// A till's shift summary — expected cash against counted cash.
    /// </summary>
    /// <remarks>
    /// A REPRINT, NOT A RECONCILIATION. This node has no till lifecycle, so
    /// every figure on it was worked out by the cloud and synced down.
    /// </remarks>
    Task<PrintedDocumentDto> ShiftSummaryAsync(
        string shiftId, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>Documents rendered but not yet on paper, oldest first.</summary>
    Task<PrintQueueDto> WaitingAsync(Caller caller, CancellationToken cancellationToken = default);

    /// <summary>Try a waiting document again.</summary>
    Task<PrintedDocumentDto> RetryAsync(
        string jobId, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Give up on a waiting document.
    /// </summary>
    /// <remarks>
    /// THIS RELEASES THE COPY NUMBER. Abandoning the paper means the print did
    /// not happen, so the log row is voided and the next attempt is an ORIGINAL
    /// again rather than coming out stamped DUPLICATE — see
    /// <c>PrintService.AbandonAsync</c>.
    /// </remarks>
    Task<bool> AbandonAsync(
        string jobId, Caller caller, CancellationToken cancellationToken = default);
}

/// <summary>Setting up the printers on this computer.</summary>
/// <remarks>
/// A SEPARATE CONTRACT FROM <see cref="IPrintService"/>, because they are
/// different jobs done by different people. A receptionist prints forty cards a
/// morning and never opens this; an administrator sets a printer up once and
/// never prints a card. Folding them together would mean every screen that
/// prints carries the permission to re-address the hospital's hardware.
/// </remarks>
public interface IPrinterService
{
    /// <summary>Every printer this node knows, with how each last behaved.</summary>
    Task<IReadOnlyList<PrinterDto>> ListAsync(
        Caller caller, CancellationToken cancellationToken = default);

    /// <summary>Add a printer or change one.</summary>
    Task<PrinterDto> SaveAsync(
        SavePrinterRequest request, Caller caller, CancellationToken cancellationToken = default);

    Task<bool> RemoveAsync(string id, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>The print queues this machine can see, so nobody types one.</summary>
    Task<IReadOnlyList<string>> DiscoverAsync(
        string transport, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>Print a page that proves a printer works, and says how it is set up.</summary>
    Task<PrintedDocumentDto> TestAsync(
        string id, Caller caller, CancellationToken cancellationToken = default);
}

/// <summary>
/// A document that was issued, and what happened to the paper.
/// </summary>
/// <remarks>
/// THE RECORD AND THE DELIVERY ARE SEPARATE FACTS AND BOTH ARE REPORTED. A
/// document can be logged and not printed — the printer was off — and the
/// console has different things to say in each case. Collapsing them into one
/// "ok" would make an offline printer look like a successful print, which is the
/// exact failure PRN-5 exists to prevent.
/// </remarks>
public sealed record PrintedDocumentDto
{
    /// <summary>The cloud's column value: <c>patient_card</c>, <c>visit_slip</c>.</summary>
    public string Document { get; init; } = "";

    public string DocumentId { get; init; } = "";

    /// <summary>PRN-4. True from the second print onwards, counted on the server.</summary>
    public bool IsDuplicate { get; init; }

    /// <summary>How many times this document has been printed, including this one.</summary>
    public int Copy { get; init; } = 1;

    public string BranchCode { get; init; } = "";

    public string PrintedAt { get; init; } = "";

    public string PrintedBy { get; init; } = "";

    /// <summary>Characters per line this was laid out for.</summary>
    public int Width { get; init; }

    /// <summary>
    /// What the paper says, line by line.
    /// </summary>
    /// <remarks>
    /// A PREVIEW, AND THE BROWSER FALLBACK. A branch with no printer configured
    /// yet still has to be able to hand a patient a card, so the console can put
    /// these lines through the browser's own print dialogue — the old path, kept
    /// as the fallback it should always have been rather than the only way.
    /// </remarks>
    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>Did it reach paper?</summary>
    public bool Delivered { get; init; }

    /// <summary>Why it did not, in a sentence a clerk can act on.</summary>
    public string? Problem { get; init; }

    /// <summary>Which printer took it, or was meant to.</summary>
    public string? Printer { get; init; }

    /// <summary>The queue entry, when it is waiting for a printer to come back.</summary>
    public string? JobId { get; init; }

    /// <summary>Where the bytes were saved, for a folder printer.</summary>
    public string? SavedTo { get; init; }
}

/// <summary>Everything waiting for a printer.</summary>
public sealed record PrintQueueDto
{
    public int Waiting { get; init; }

    public IReadOnlyList<PrintJobDto> Jobs { get; init; } = [];
}

public sealed record PrintJobDto
{
    public string Id { get; init; } = "";

    public string Document { get; init; } = "";

    public string DocumentId { get; init; } = "";

    public int Copy { get; init; } = 1;

    public string? Printer { get; init; }

    public int Attempts { get; init; }

    public string? LastError { get; init; }

    public string QueuedAt { get; init; } = "";

    public string? QueuedBy { get; init; }
}

public sealed record PrinterDto
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string Role { get; init; } = "";

    public string Transport { get; init; } = "";

    public string Address { get; init; } = "";

    public string Paper { get; init; } = "";

    /// <summary>The make — a <c>PrinterModel</c> id.</summary>
    public string Model { get; init; } = "";

    /// <summary>What the model is called on the printer's own case.</summary>
    /// <remarks>
    /// SENT ALONGSIDE THE ID so a printer's row reads "Xprinter 80mm" rather
    /// than "xprinter-80". The console must not carry its own copy of the
    /// labels: the catalogue is what this build understands, and a browser
    /// holding a stale copy of it would name a model the node does not have.
    /// </remarks>
    public string ModelLabel { get; init; } = "";

    /// <summary>Whether this model has a cutter at all.</summary>
    public bool HasCutter { get; init; }

    /// <summary>Whether this model has a cash drawer socket at all.</summary>
    public bool HasDrawer { get; init; }

    public int Width { get; init; }

    public bool IsDefault { get; init; }

    public bool IsEnabled { get; init; }

    public bool CutPaper { get; init; }

    public bool OpenDrawer { get; init; }

    public string? LastOkAt { get; init; }

    public string? LastError { get; init; }

    public string? LastErrorAt { get; init; }
}

public sealed record SavePrinterRequest
{
    /// <summary>Empty to add a new one.</summary>
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string Role { get; init; } = "";

    public string Transport { get; init; } = "";

    public string Address { get; init; } = "";

    public string Paper { get; init; } = "";

    /// <summary>The make — a <c>PrinterModel</c> id. Empty means the fallback.</summary>
    public string Model { get; init; } = "";

    public bool IsDefault { get; init; }

    public bool IsEnabled { get; init; } = true;

    public bool CutPaper { get; init; } = true;

    public bool OpenDrawer { get; init; }
}

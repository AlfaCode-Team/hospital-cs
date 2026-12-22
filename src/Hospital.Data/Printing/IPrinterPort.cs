using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Hospital.Data.Printing;

/// <summary>What a printer is for. The role is what code asks for, never a name.</summary>
/// <remarks>
/// STRING CONSTANTS AND NOT AN ENUM, like <see cref="Policy.AccessLevel"/> and
/// <c>VisitStatus</c>: the value is stored in a column and travels in JSON, so
/// the string IS the vocabulary. An enum would need mapping at both ends, and
/// the mapping is where a typo becomes a silent default.
/// </remarks>
public static class PrinterRole
{
    /// <summary>A till roll: receipts, invoices, slips, cards.</summary>
    public const string Receipt = "receipt";

    /// <summary>Big paper: lab sheets, claim forms, shift summaries, reports.</summary>
    public const string Report = "report";

    /// <summary>Small adhesive labels: specimen tubes, drug bags.</summary>
    public const string Label = "label";

    public static readonly string[] All = [Receipt, Report, Label];

    public static bool Known(string? role) => Array.IndexOf(All, role) >= 0;
}

/// <summary>How the node reaches a printer.</summary>
public static class PrinterTransport
{
    /// <summary>
    /// A socket to the printer's RAW port, 9100 by default.
    /// </summary>
    /// <remarks>
    /// THE ONE TO PREFER, AND THE REASON IS DEPLOYMENT. Every networked ESC/POS
    /// printer speaks it, no driver is installed on any workstation, and the
    /// printer does not care which machine is talking to it — so moving the node
    /// to a different PC changes nothing. A USB printer needs a driver on the
    /// one machine it is plugged into, and that machine then has to be the node.
    /// </remarks>
    public const string Tcp = "tcp";

    /// <summary>A Windows print queue, written through the spooler as RAW.</summary>
    public const string Windows = "windows";

    /// <summary>A CUPS queue — macOS and Linux.</summary>
    public const string Cups = "cups";

    /// <summary>
    /// A directory on disk, one file per job.
    /// </summary>
    /// <remarks>
    /// NOT ONLY FOR DEVELOPMENT. It is also PRN-5's "save as PDF": a branch with
    /// no working printer at all still has to be able to hand a patient
    /// something, and a PDF in a watched folder is what a phone photographs or
    /// another machine prints. The tests use it because it is the only transport
    /// whose success can be asserted without hardware.
    /// </remarks>
    public const string Folder = "folder";

    public static readonly string[] All = [Tcp, Windows, Cups, Folder];

    public static bool Known(string? transport) => Array.IndexOf(All, transport) >= 0;
}

/// <summary>The paper a document is laid out for.</summary>
public static class PaperKind
{
    public const string Roll80 = "roll80";

    public const string Roll58 = "roll58";

    public const string A4 = "a4";

    public const string A5 = "a5";

    public static readonly string[] All = [Roll80, Roll58, A4, A5];

    public static bool Known(string? paper) => Array.IndexOf(All, paper) >= 0;

    /// <summary>Whether this paper takes ESC/POS bytes or a page description.</summary>
    public static bool IsRoll(string? paper) => paper is Roll80 or Roll58;

    /// <summary>
    /// How many characters fit across.
    /// </summary>
    /// <remarks>
    /// A4 AND A5 ANSWER TOO, in a monospaced measure, because the page renderer
    /// lays out the same line model as the roll does. One document definition
    /// then prints on either, which is what lets a branch with no thermal
    /// printer put a receipt on A5 and carry on working.
    /// </remarks>
    public static int Columns(string? paper) => paper switch
    {
        Roll58 => EscPos.Roll58Width,
        A4 => 80,
        A5 => 56,
        _ => EscPos.Roll80Width,
    };
}

/// <summary>What is being sent, and in what language.</summary>
public sealed record PrintPayload
{
    /// <summary>ESC/POS control bytes — a thermal printer.</summary>
    public const string EscPosKind = "escpos";

    /// <summary>A PDF document — big paper.</summary>
    public const string PdfKind = "pdf";

    /// <summary>Plain text, newline separated.</summary>
    public const string TextKind = "text";

    public required string Kind { get; init; }

    public required byte[] Bytes { get; init; }

    /// <summary>A name for the job, as a spooler or a folder would show it.</summary>
    public string Title { get; init; } = "Hospital document";

    public static PrintPayload EscPosJob(byte[] bytes, string title) =>
        new() { Kind = EscPosKind, Bytes = bytes, Title = title };

    public static PrintPayload PdfJob(byte[] bytes, string title) =>
        new() { Kind = PdfKind, Bytes = bytes, Title = title };

    /// <summary>The extension a folder transport should write this under.</summary>
    public string Extension => Kind switch
    {
        PdfKind => ".pdf",
        EscPosKind => ".bin",
        _ => ".txt",
    };
}

/// <summary>Where a job is going: one printer, resolved.</summary>
public sealed record PrinterTarget
{
    public string Id { get; init; } = "";

    public required string Name { get; init; }

    public required string Transport { get; init; }

    public required string Address { get; init; }

    public string Role { get; init; } = PrinterRole.Receipt;

    public string Paper { get; init; } = PaperKind.Roll80;

    /// <summary>
    /// The make of printer — <see cref="PrinterModel"/>.
    /// </summary>
    /// <remarks>
    /// IT DECIDES ONE THING AT PRINT TIME, the cut command, and supplies the
    /// defaults for the rest when the printer is first set up. Anything stored
    /// before the column existed reads as the fallback and behaves as it always
    /// did.
    /// </remarks>
    public string Model { get; init; } = PrinterModel.Fallback;

    /// <summary>Cut the roll when the job ends. Meaningless on big paper.</summary>
    public bool CutPaper { get; init; } = true;

    public bool OpenDrawer { get; init; }

    public bool IsDefault { get; init; }

    public bool IsEnabled { get; init; } = true;

    public string? LastOkAt { get; init; }

    public string? LastError { get; init; }

    public string? LastErrorAt { get; init; }

    /// <summary>How wide a document for this printer should be laid out.</summary>
    public int Columns => PaperKind.Columns(Paper);

    /// <summary>
    /// The cut command this printer answers to.
    /// </summary>
    /// <remarks>
    /// A PRINTER WITH NO CUTTER OVERRIDES THE TICK BOX. A 58mm desk model has
    /// nothing to cut with, so "cut the paper" on such a row is a setting that
    /// could only ever be a mistake — the paper feeds out to be torn off either
    /// way, and resolving it here keeps every caller from having to know.
    /// </remarks>
    public string CutStyle => PrinterModel.Of(Model).Cut;
}

/// <summary>What happened when the bytes were handed over.</summary>
/// <remarks>
/// A RESULT AND NOT AN EXCEPTION, because "the printer is off" is an ordinary
/// Tuesday and not an exceptional condition. The caller has something specific
/// to do about it — queue the job, tell the clerk, release the copy number — and
/// code that has to catch an exception to do the ordinary thing ends up catching
/// the programming errors with it.
/// </remarks>
public sealed record PrintDelivery
{
    public bool Delivered { get; init; }

    /// <summary>Null when it worked. A sentence an operator can act on when it did not.</summary>
    public string? Problem { get; init; }

    /// <summary>Where the bytes ended up, when that is a place — the folder transport.</summary>
    public string? Path { get; init; }

    public static PrintDelivery Ok(string? path = null) => new() { Delivered = true, Path = path };

    public static PrintDelivery Failed(string problem) => new() { Delivered = false, Problem = problem };
}

/// <summary>
/// Sending bytes at a printer.
/// </summary>
/// <remarks>
/// <para>
/// A PROJECT PORT, NOT A KERNEL ONE. The kernel declares nine ports and none of
/// them is a printer, and that is correct — a printer is not something every
/// application on this platform has. It is bound through <c>PortBinder</c> in
/// the node's composition exactly as <see cref="Policy.IPermits"/> is: one
/// instance for the process, reachable from every module's scope, because a
/// printer is stateless infrastructure and six of the modules still to be built
/// print something.
/// </para>
/// <para>
/// IT KNOWS NOTHING ABOUT DOCUMENTS. It takes bytes and a destination. What a
/// receipt says is <c>DocumentBuilder</c>'s business and what gets logged is
/// <c>PrintService</c>'s; keeping those apart is what lets the same port carry a
/// receipt, a lab sheet and a specimen label without learning about any of them.
/// </para>
/// </remarks>
public interface IPrinterPort
{
    /// <summary>Send one job to one printer, and say whether it arrived.</summary>
    Task<PrintDelivery> SendAsync(
        PrinterTarget printer,
        PrintPayload payload,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The print queues this machine can see, for a transport.
    /// </summary>
    /// <remarks>
    /// SO THAT NOBODY TYPES A QUEUE NAME. A misspelled Windows queue fails with
    /// "the printer name is invalid" at the moment a patient is waiting for a
    /// receipt; offering the list turns that into a choice. Returns empty for
    /// transports that have nothing to enumerate — a TCP address is not
    /// discoverable without scanning the network, which this will not do.
    /// </remarks>
    Task<IReadOnlyList<string>> DiscoverAsync(
        string transport,
        CancellationToken cancellationToken = default);
}

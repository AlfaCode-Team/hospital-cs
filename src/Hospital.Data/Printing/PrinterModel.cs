using System;
using System.Collections.Generic;

namespace Hospital.Data.Printing;

/// <summary>How a printer is told to cut the roll.</summary>
/// <remarks>
/// <para>
/// THREE STYLES, BECAUSE "ESC/POS COMPATIBLE" IS NOT ONE LANGUAGE. The cut is
/// the command clones disagree about most: Epson defines several functions of
/// <c>GS V</c> and a printer need only implement one of them to call itself
/// compatible. Everything else this node sends — initialise, align, bold,
/// double-height, the drawer kick — is implemented identically by every thermal
/// printer in common use, which is why none of them is a setting.
/// </para>
/// <para>
/// A WRONG CUT STYLE IS A SILENT FAULT, and that is why it is a property of the
/// model rather than something to discover. A printer that does not recognise
/// the command simply does not cut: the receipt prints correctly and stays
/// attached, so the clerk tears it off and nobody raises it for months.
/// </para>
/// </remarks>
public static class CutCommand
{
    /// <summary>
    /// <c>GS V 66 0</c> — feed to the cutter, then a partial cut.
    /// </summary>
    /// <remarks>
    /// THE ONE TO PREFER AND THE DEFAULT. Epson calls it Function B, and it is
    /// what every 80mm printer with an auto-cutter in this market implements.
    /// </remarks>
    public const string FeedAndCut = "feed_and_cut";

    /// <summary>
    /// <c>GS V 1</c> — a partial cut where it stands, with no feed of its own.
    /// </summary>
    /// <remarks>
    /// FUNCTION A, FOR THE FIRMWARE THAT ONLY HAS THAT ONE. The node feeds the
    /// paper itself before sending it, so the cut still lands below the last
    /// line rather than through it — which is the whole reason the feed is not
    /// left to the command.
    /// </remarks>
    public const string Cut = "cut";

    /// <summary>No cutter on this printer: feed the paper out to be torn off.</summary>
    /// <remarks>
    /// THE 58mm DESK PRINTERS, WHICH MOSTLY HAVE NO CUTTER AT ALL. Sending a cut
    /// command to one is harmless — it is ignored — but saying so here is what
    /// lets the settings screen stop offering "cut the paper" to a printer that
    /// cannot, instead of leaving a tick box that does nothing.
    /// </remarks>
    public const string None = "none";

    public static readonly string[] All = [FeedAndCut, Cut, None];

    public static bool Known(string? style) => Array.IndexOf(All, style) >= 0;
}

/// <summary>
/// A make of printer, and what this node may assume about it.
/// </summary>
/// <remarks>
/// <para>
/// WHAT THIS EXISTS FOR IS THE PERSON SETTING IT UP. Before it, adding the till
/// printer meant choosing a transport, a role and a paper kind, and knowing that
/// <c>roll80</c> is the 80mm one — three decisions in a vocabulary nobody at a
/// reception desk has. The printer they are holding has a label on it, so the
/// question this node asks is now the one they can answer: which printer is it?
/// Everything else is filled in from here.
/// </para>
/// <para>
/// IT IS A DEFAULTS CATALOGUE AND NOT A DRIVER. Choosing a model fills the
/// paper, the cut style and the drawer; every one of them can still be changed
/// afterwards, because the next branch will buy something not on this list and
/// must not be stuck. The only field the node actually OBEYS at print time is
/// <see cref="Cut"/> — see <see cref="PrintableDocument.PayloadFor"/>.
/// </para>
/// <para>
/// THE XPRINTER ENTRIES ARE THE REQUESTED ONES. A branch asked for the Xprinter
/// receipt printer by name; it speaks ESC/POS, so the bytes were never the
/// problem, but "Xprinter XP-80" on a list is the difference between a printer
/// that works on the first morning and one somebody gives up on. The two entries
/// differ in the two ways that matter on paper: the 58mm roll is 32 characters
/// wide, not 48, and the small desk models have no cutter.
/// </para>
/// </remarks>
public sealed record PrinterModel
{
    /// <summary>The stored value — <c>node_printers.model</c>.</summary>
    public required string Id { get; init; }

    /// <summary>What the settings screen offers, in the words on the printer's own case.</summary>
    public required string Label { get; init; }

    /// <summary>The paper this model holds.</summary>
    public required string Paper { get; init; }

    /// <summary>Which cut command this model understands.</summary>
    public required string Cut { get; init; }

    /// <summary>Whether it has a drawer kick port at all.</summary>
    public required bool HasDrawer { get; init; }

    /// <summary>The transport to offer first for this model.</summary>
    public string Transport { get; init; } = PrinterTransport.Windows;

    /// <summary>A sentence for the person setting it up.</summary>
    public string Hint { get; init; } = "";

    /// <summary>Whether this model takes ESC/POS at all.</summary>
    public bool IsThermal => PaperKind.IsRoll(Paper);

    /// <summary>
    /// An Xprinter 80mm thermal printer.
    /// </summary>
    /// <remarks>
    /// THE DEFAULT FOR A NEW PRINTER, because it is what the branches buy. The
    /// 80mm Xprinters carry an auto-cutter and a drawer port, and the USB models
    /// install a Windows queue — which is why the transport offered first is the
    /// Windows one rather than the network one the rest of this code prefers.
    /// </remarks>
    public const string Xprinter80 = "xprinter-80";

    public const string Xprinter58 = "xprinter-58";

    public const string EscPos80 = "escpos-80";

    public const string EscPos58 = "escpos-58";

    public const string EscPosPlainCut = "escpos-80-plain-cut";

    public const string Page = "page";

    /// <summary>
    /// Every model this build knows, in the order the screen offers them.
    /// </summary>
    /// <remarks>
    /// THE XPRINTERS FIRST AND THEN THE GENERIC ONES, which is not favouritism:
    /// a list is read from the top, and the first two entries are what is
    /// actually on the desks. "Another make" below them is what keeps the list
    /// from being a wall the next purchase runs into.
    /// </remarks>
    public static readonly IReadOnlyList<PrinterModel> Catalogue =
    [
        new()
        {
            Id = Xprinter80,
            Label = "Xprinter 80mm (XP-80, XP-Q200, XP-N160)",
            Paper = PaperKind.Roll80,
            Cut = CutCommand.FeedAndCut,
            HasDrawer = true,
            Transport = PrinterTransport.Windows,
            Hint = "The usual till printer: 80mm roll, cuts the paper, and has a cash drawer socket. "
                + "Plugged in by USB it appears in Printers & scanners once the Xprinter driver is "
                + "installed; a network one is reached by its address instead.",
        },
        new()
        {
            Id = Xprinter58,
            Label = "Xprinter 58mm (XP-58, XP-58IIH)",
            Paper = PaperKind.Roll58,
            Cut = CutCommand.None,
            HasDrawer = false,
            Transport = PrinterTransport.Windows,
            Hint = "The small desk printer. The roll is 58mm, so a receipt is laid out 32 characters "
                + "wide instead of 48, and these models have no cutter — the paper feeds out to be "
                + "torn off.",
        },
        new()
        {
            Id = EscPos80,
            Label = "Another 80mm thermal printer (ESC/POS)",
            Paper = PaperKind.Roll80,
            Cut = CutCommand.FeedAndCut,
            HasDrawer = true,
            Transport = PrinterTransport.Tcp,
            Hint = "Any 80mm thermal printer that speaks ESC/POS — Epson, Bixolon, Rongta and most "
                + "others. Print the test page to check the width and the cut.",
        },
        new()
        {
            Id = EscPos58,
            Label = "Another 58mm thermal printer (ESC/POS)",
            Paper = PaperKind.Roll58,
            Cut = CutCommand.FeedAndCut,
            HasDrawer = false,
            Transport = PrinterTransport.Tcp,
            Hint = "A 58mm thermal printer. If its cutter does not respond, change the cut to "
                + "'none' and the paper will feed out to be torn off.",
        },
        new()
        {
            Id = EscPosPlainCut,
            Label = "80mm thermal printer whose cutter ignores the usual command",
            Paper = PaperKind.Roll80,
            Cut = CutCommand.Cut,
            HasDrawer = true,
            Transport = PrinterTransport.Tcp,
            Hint = "Choose this only when the test page prints correctly but the paper is never cut. "
                + "It sends the older cut command, which some firmware is built for.",
        },
        new()
        {
            Id = Page,
            Label = "An office printer on A4 or A5",
            Paper = PaperKind.A4,
            Cut = CutCommand.None,
            HasDrawer = false,
            Transport = PrinterTransport.Windows,
            Hint = "A laser or inkjet. Documents go to it as plain text through the printer's own "
                + "driver, so nothing has to be installed here.",
        },
    ];

    /// <summary>
    /// What a printer with no model recorded is treated as.
    /// </summary>
    /// <remarks>
    /// EVERY PRINTER SET UP BEFORE THIS COLUMN EXISTED IS ONE. The value is
    /// chosen so that those printers behave exactly as they did: an 80mm roll,
    /// cut with <c>GS V 66 0</c>, which is what the builder sent unconditionally.
    /// A node that updates must not start cutting differently.
    /// </remarks>
    public const string Fallback = EscPos80;

    public static readonly string[] All =
        [Xprinter80, Xprinter58, EscPos80, EscPos58, EscPosPlainCut, Page];

    public static bool Known(string? model) => Array.IndexOf(All, model) >= 0;

    /// <summary>The model with this id, or the fallback.</summary>
    /// <remarks>
    /// IT NEVER RETURNS NULL, and that is deliberate. This is asked at the
    /// moment a receipt is being rendered for a patient who is standing there;
    /// an unrecognised value in the column — a hand-edited row, a node rolled
    /// back to an older build — must print on the commonest printer rather than
    /// throw.
    /// </remarks>
    public static PrinterModel Of(string? id)
    {
        foreach (var model in Catalogue)
        {
            if (string.Equals(model.Id, id, StringComparison.Ordinal))
            {
                return model;
            }
        }

        foreach (var model in Catalogue)
        {
            if (string.Equals(model.Id, Fallback, StringComparison.Ordinal))
            {
                return model;
            }
        }

        throw new InvalidOperationException("The printer catalogue has no fallback model in it.");
    }
}

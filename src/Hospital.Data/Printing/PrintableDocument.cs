using System;
using System.Collections.Generic;

namespace Hospital.Data.Printing;

/// <summary>
/// A rendered document, in every form it might have to leave in.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD'S <c>DocumentBuilder::render()</c> ENVELOPE, SAME FIELDS. It
/// returns <c>text</c>, <c>lines</c> and base64 <c>escpos</c> together so that a
/// client can preview, lay out or print from one response, and so a reprint
/// months later cannot differ from the original. This node answers the same
/// shape for the same reason, plus one the cloud does not have: it also PRINTS
/// it, so the forms have to be produced from a single pass or the paper and the
/// preview drift apart.
/// </para>
/// <para>
/// ONE LAYOUT SERVES BOTH PAPER SIZES, which is the reason there is no second
/// renderer for A4. Every document here is lines of fixed-pitch text with rules
/// between them, and <see cref="EscPos"/> already produces exactly that — so
/// the roll and the page are the same document at two widths, not two documents.
/// A receipt reprinted onto A5 when the thermal printer has died says the same
/// words in the same order.
/// </para>
/// </remarks>
public sealed record PrintableDocument
{
    /// <summary>The <c>hms_print_log.document</c> value: <c>receipt</c>, <c>patient_card</c>.</summary>
    public required string Document { get; init; }

    public required string DocumentId { get; init; }

    /// <summary>PRN-4. True from the second print onwards, decided on the server.</summary>
    public bool IsDuplicate { get; init; }

    public int Copy { get; init; } = 1;

    /// <summary>The characters per line this was laid out for.</summary>
    public int Width { get; init; } = EscPos.Roll80Width;

    public string Text { get; init; } = "";

    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>The ESC/POS stream, for a thermal printer.</summary>
    public byte[] EscPosBytes { get; init; } = [];

    /// <summary>Build the envelope from a finished <see cref="EscPos"/> document.</summary>
    public static PrintableDocument From(
        EscPos printer,
        string document,
        string documentId,
        int copy)
    {
        ArgumentNullException.ThrowIfNull(printer);

        return new PrintableDocument
        {
            Document = document,
            DocumentId = documentId,
            Copy = copy,
            IsDuplicate = copy > 1,
            Width = printer.Width,
            Text = printer.Text(),
            Lines = printer.Lines(),
            EscPosBytes = printer.Bytes(),
        };
    }

    /// <summary>
    /// What to send to a particular printer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ONE PLACE DECIDES THIS, which is why it is a method here and not a branch
    /// inside each service. Four transports and four papers is sixteen
    /// combinations, and the ones that do not work fail in ways that waste
    /// paper: a PDF through a Windows queue prints its own source code.
    /// </para>
    /// <para>
    /// A ROLL ALWAYS TAKES ESC/POS — that is what the control codes are for, and
    /// it is the only way to cut the paper or kick the drawer.
    /// </para>
    /// <para>
    /// BIG PAPER TAKES A PDF WHERE SOMETHING WILL RENDER IT and plain text
    /// otherwise. CUPS renders PDF with its own filters and a folder is a file
    /// somebody opens, so both get the PDF. A Windows queue gets TEXT, which the
    /// spooler's print processor renders through whatever driver the printer has
    /// — that one line is what makes A4 work on Windows with no dependency.
    /// </para>
    /// <para>
    /// BIG PAPER OVER A RAW SOCKET GETS TEXT, and this is the one combination
    /// stated as a judgement rather than a fact. A PCL printer prints plain
    /// ASCII sent to port 9100; a PostScript-only one would treat it as a
    /// program and print nothing useful, and a PDF would fare the other way
    /// round. There is no way to tell which from an address, so it takes the
    /// commoner case — and the settings screen's test print is there to settle
    /// it in ten seconds rather than during a patient's discharge.
    /// </para>
    /// </remarks>
    public PrintPayload PayloadFor(PrinterTarget printer)
    {
        ArgumentNullException.ThrowIfNull(printer);

        var title = Copy > 1
            ? $"{Document} {DocumentId} (copy {Copy})"
            : $"{Document} {DocumentId}";

        if (PaperKind.IsRoll(printer.Paper))
        {
            return PrintPayload.EscPosJob(WithTrailer(printer), title);
        }

        if (printer.Transport is PrinterTransport.Cups or PrinterTransport.Folder)
        {
            return PrintPayload.PdfJob(PdfPage.Render(Lines, printer.Paper), title);
        }

        return new PrintPayload
        {
            Kind = PrintPayload.TextKind,
            Bytes = System.Text.Encoding.ASCII.GetBytes(Ascii.Fold(Text)),
            Title = title,
        };
    }

    /// <summary>
    /// The document's bytes with this printer's cut and drawer on the end.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WHERE "CUT THE PAPER" AND "OPEN THE CASH DRAWER" ACTUALLY HAPPEN. Both
    /// were stored on the printer, shown on its row and offered in its form for
    /// a release before this, and neither did anything: the document builder cut
    /// every roll unconditionally and nothing ever called
    /// <see cref="EscPos.OpenDrawer"/> at all. A till with a drawer wired to the
    /// printer simply never opened, which is not a setting that looks broken —
    /// it looks like a drawer that was never wired up.
    /// </para>
    /// <para>
    /// IT IS APPENDED HERE AND NOT RENDERED INTO THE DOCUMENT because this is
    /// the one method that knows the printer. The same rendered document is
    /// previewed on a screen, written to a PDF, reprinted onto A5 and queued for
    /// retry; only the roll wants control codes on the end of it, and the
    /// queued bytes are what <see cref="PayloadFor"/> returned, so a job that
    /// prints tomorrow morning cuts exactly as it would have today.
    /// </para>
    /// </remarks>
    private byte[] WithTrailer(PrinterTarget printer)
    {
        var trailer = EscPos.Trailer(printer.OpenDrawer, printer.CutPaper, printer.CutStyle);

        if (trailer.Length == 0)
        {
            return EscPosBytes;
        }

        var stream = new byte[EscPosBytes.Length + trailer.Length];

        EscPosBytes.CopyTo(stream, 0);
        trailer.CopyTo(stream, EscPosBytes.Length);

        return stream;
    }

    /// <summary>The PDF of this document, whatever the printer wants.</summary>
    /// <remarks>
    /// PRN-5's fallback as an explicit request: "the printer is broken, give me
    /// the file". Laid out for A4 because that is what a branch office has in
    /// the drawer.
    /// </remarks>
    public byte[] ToPdf(string paper = PaperKind.A4) => PdfPage.Render(Lines, paper);
}

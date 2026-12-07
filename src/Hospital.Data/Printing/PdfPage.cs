using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Hospital.Data.Printing;

/// <summary>
/// The same lines, on big paper, as a PDF.
/// </summary>
/// <remarks>
/// <para>
/// PRN-5's SAVE-AS-PDF, AND BIG PAPER THROUGH CUPS. A branch whose thermal
/// printer has died still has to hand the patient something, and a hospital
/// prints plenty that was never meant for a till roll — a lab sheet, a claim
/// form, a shift summary with two signature lines.
/// </para>
/// <para>
/// WRITTEN BY HAND, WITH NO DEPENDENCY, AND THAT IS A JUDGEMENT RATHER THAN
/// PRIDE. A PDF library would bring layout, images, embedded fonts and a
/// supply-chain surface, to render documents that are lines of fixed-pitch text
/// with rules between them. The whole format needed here is: one base-14 font
/// that every reader and every printer already has, a text object, and an
/// accurate cross-reference table. Base-14 means no font file to embed, no
/// licence to carry, and no glyph that fails to render on a printer bought in
/// Kampala.
/// </para>
/// <para>
/// COURIER, AND NOT FOR LOOKS. Every document in this system is laid out in
/// COLUMNS — <see cref="EscPos.Pair"/> puts an amount hard against the right
/// margin by counting characters. In a proportional font that arithmetic is
/// wrong and every total drifts; in a fixed-pitch one the page is the roll, just
/// wider.
/// </para>
/// </remarks>
internal static class PdfPage
{
    /// <summary>Courier's advance width: 600/1000 of the point size, for every glyph.</summary>
    private const double Advance = 0.6;

    private const double Margin = 36;      // half an inch
    private const double FontSize = 9;
    private const double LineHeight = 11;

    /// <summary>Render lines as a PDF. One page per <paramref name="paper"/>-full.</summary>
    internal static byte[] Render(IReadOnlyList<string> lines, string paper)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var (width, height) = Size(paper);
        var perPage = Math.Max(1, (int)((height - (Margin * 2)) / LineHeight));
        var pages = Paginate(lines, perPage);

        // THE OBJECT NUMBERS ARE FIXED BEFORE ANYTHING IS WRITTEN, because an
        // xref table is a list of BYTE OFFSETS and every one of them has to be
        // exact. A reader given a wrong offset reports the file as damaged and
        // shows nothing — there is no partial rendering to notice the mistake by.
        //   1        catalog
        //   2        page tree
        //   3        font
        //   4..      page, then its content stream, per page
        var objects = new List<string>();
        var kids = new StringBuilder();

        for (var index = 0; index < pages.Count; index++)
        {
            kids.Append(4 + (index * 2)).Append(" 0 R ");
        }

        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");

        objects.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"<< /Type /Pages /Kids [ {kids.ToString().TrimEnd()} ] /Count {pages.Count} >>"));

        objects.Add(
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>");

        for (var index = 0; index < pages.Count; index++)
        {
            var contentNumber = 5 + (index * 2);

            objects.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent 2 0 R /MediaBox [ 0 0 {width:0.##} {height:0.##} ] "
                + $"/Resources << /Font << /F1 3 0 R >> >> /Contents {contentNumber} 0 R >>"));

            var stream = Content(pages[index], height);

            objects.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"<< /Length {Encoding.ASCII.GetByteCount(stream)} >>\nstream\n{stream}\nendstream"));
        }

        return Assemble(objects);
    }

    /// <summary>How wide this paper is, in characters, at the size used here.</summary>
    internal static int Columns(string paper)
    {
        var (width, _) = Size(paper);

        return (int)((width - (Margin * 2)) / (FontSize * Advance));
    }

    private static (double Width, double Height) Size(string paper) => paper switch
    {
        // A5 is A4 folded: 148 x 210 mm against 210 x 297, in points.
        PaperKind.A5 => (419.53, 595.28),
        _ => (595.28, 841.89),
    };

    private static List<List<string>> Paginate(IReadOnlyList<string> lines, int perPage)
    {
        var pages = new List<List<string>>();
        var page = new List<string>(perPage);

        foreach (var line in lines)
        {
            page.Add(line);

            if (page.Count == perPage)
            {
                pages.Add(page);
                page = new List<string>(perPage);
            }
        }

        if (page.Count > 0 || pages.Count == 0)
        {
            pages.Add(page);
        }

        return pages;
    }

    /// <summary>One page's text object.</summary>
    private static string Content(IReadOnlyList<string> lines, double height)
    {
        var content = new StringBuilder();

        content.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"BT\n/F1 {FontSize:0.##} Tf\n{LineHeight:0.##} TL\n"
            + $"{Margin:0.##} {height - Margin - FontSize:0.##} Td\n"));

        foreach (var line in lines)
        {
            // Tj THEN T*: show this line, then move down one leading. An empty
            // line still needs the T*, or the blank lines a document uses for
            // spacing collapse and every rule lands against its neighbour.
            content.Append('(').Append(Escape(line)).Append(") Tj\nT*\n");
        }

        content.Append("ET");

        return content.ToString();
    }

    /// <summary>
    /// A PDF literal string.
    /// </summary>
    /// <remarks>
    /// THREE CHARACTERS ARE SYNTAX AND MUST BE ESCAPED: the parentheses that
    /// delimit the string and the backslash that escapes them. An unescaped '('
    /// in a patient's name — "MUGISHA (Baby)", which is exactly how a newborn is
    /// recorded before they are named — opens a nested string the reader never
    /// sees closed, and the rest of the document silently disappears.
    /// </remarks>
    private static string Escape(string line)
    {
        var folded = Ascii.Fold(line);
        var escaped = new StringBuilder(folded.Length + 8);

        foreach (var character in folded)
        {
            if (character is '(' or ')' or '\\')
            {
                escaped.Append('\\');
            }

            // A control character would end the line inside the literal.
            escaped.Append(char.IsControl(character) ? ' ' : character);
        }

        return escaped.ToString();
    }

    /// <summary>
    /// Lay the objects out and build the cross-reference table.
    /// </summary>
    /// <remarks>
    /// OFFSETS MEASURED IN BYTES AS WRITTEN, not in characters. Every string
    /// here is ASCII by the time it arrives — <see cref="Escape"/> folds it —
    /// so the two agree; measuring the bytes anyway is what keeps that true if
    /// anything above ever stops folding.
    /// </remarks>
    private static byte[] Assemble(IReadOnlyList<string> objects)
    {
        var output = new List<byte>(4096);
        var offsets = new long[objects.Count + 1];

        void Write(string text) => output.AddRange(Encoding.ASCII.GetBytes(text));

        Write("%PDF-1.4\n");

        for (var index = 0; index < objects.Count; index++)
        {
            offsets[index + 1] = output.Count;

            Write(string.Create(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n"));
        }

        var startxref = output.Count;

        Write(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n"));

        // THE FREE-LIST HEAD, AND ITS FORMAT IS EXACT. Every xref entry is
        // twenty bytes including the two-byte terminator; a reader that counts
        // rather than parses — and some do — misreads the whole table if one
        // entry is nineteen.
        Write("0000000000 65535 f \n");

        for (var index = 1; index <= objects.Count; index++)
        {
            Write(string.Create(CultureInfo.InvariantCulture, $"{offsets[index]:D10} 00000 n \n"));
        }

        Write(string.Create(
            CultureInfo.InvariantCulture,
            $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{startxref}\n%%EOF\n"));

        return [.. output];
    }
}

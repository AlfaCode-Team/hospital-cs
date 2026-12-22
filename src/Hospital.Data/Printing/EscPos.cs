using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Hospital.Data.Printing;

/// <summary>
/// ESC/POS for a thermal receipt printer — PRN-1.
/// </summary>
/// <remarks>
/// <para>
/// "Receipts print on an 80mm thermal receipt printer (ESC/POS, USB or network),
/// without a print dialog if possible."
/// </para>
/// <para>
/// A TRANSCRIPTION OF THE CLOUD'S <c>EscPos.php</c>, METHOD FOR METHOD, and that
/// is deliberate rather than lazy. The cloud renders the same seven documents
/// for the same printers; two layout engines for one paper size would drift, and
/// the drift would show up as a receipt that looks different depending on
/// whether the branch was online when it was issued. Where this file differs
/// from the PHP one, the difference is commented.
/// </para>
/// <para>
/// THE NODE IS WHERE THESE BYTES FINALLY GO SOMEWHERE. The cloud builds them and
/// hands them to a browser, which cannot open a socket — which is why PRN-5 and
/// PRN-6 are unimplemented on that side. This node runs on the hospital's own
/// LAN, so it sends them itself; see <see cref="IPrinterPort"/>.
/// </para>
/// </remarks>
public sealed class EscPos
{
    /// <summary>
    /// 80mm at Font A, on every ESC/POS printer in common use.
    /// </summary>
    /// <remarks>
    /// The cloud's <c>EscPos::WIDTH</c>. Kept as a named constant with the same
    /// value because <c>PrintingTests</c> pins the two together: a receipt laid
    /// out for 48 columns and printed on a device expecting 42 wraps every line,
    /// which on a till roll means a receipt twice as long and unreadable.
    /// </remarks>
    public const int Roll80Width = 48;

    /// <summary>58mm at Font A — the small rolls, common on portable printers.</summary>
    public const int Roll58Width = 32;

    private const char Esc = '\x1B';
    private const char Gs = '\x1D';

    private readonly List<byte> _buffer = [];
    private readonly StringBuilder _plain = new();

    private EscPos(int width) => Width = width;

    /// <summary>How many characters fit on a line.</summary>
    public int Width { get; }

    /// <summary>
    /// Start a document.
    /// </summary>
    /// <remarks>
    /// WIDTH IS A PARAMETER HERE AND A CONSTANT ON THE CLOUD, because the node
    /// is the side that knows which printer it is talking to. A branch with a
    /// 58mm printer at the triage desk is an ordinary thing; the cloud never has
    /// to know, since it does not deliver the bytes.
    /// </remarks>
    public static EscPos Begin(int width = Roll80Width)
    {
        if (width < 16 || width > 160)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                width,
                "A paper width is between 16 and 160 characters. Outside that it is a mistake, "
                + "and a mistake here wraps every line of every receipt.");
        }

        var printer = new EscPos(width);

        // Initialise: clears any state the last job left. Without it a receipt
        // printed after one that ended mid-bold comes out bold.
        return printer.Control(Esc, '@');
    }

    /// <summary>Raw bytes, with nothing added to the plain-text rendering.</summary>
    public EscPos Control(params char[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        foreach (var value in bytes)
        {
            _buffer.Add((byte)value);
        }

        return this;
    }

    public EscPos Align(string where)
    {
        var code = where switch
        {
            "center" => (char)1,
            "right" => (char)2,
            _ => (char)0,
        };

        return Control(Esc, 'a', code);
    }

    public EscPos Bold(bool on) => Control(Esc, 'E', on ? (char)1 : (char)0);

    /// <summary>Double height and width — the hospital's name, the DUPLICATE banner.</summary>
    public EscPos Big(bool on) => Control(Gs, '!', on ? (char)0x11 : (char)0x00);

    /// <summary>
    /// One line of text, wrapped at the paper's width.
    /// </summary>
    /// <remarks>
    /// The text goes into BOTH outputs: the byte stream for the printer and the
    /// plain rendering for a screen preview and the PDF fallback. The cloud
    /// derives its text by stripping control codes out of the byte stream with a
    /// regular expression; collecting it as it is written is the same result
    /// without a second parser that can disagree with the first.
    /// </remarks>
    public EscPos Line(string text = "")
    {
        var wrapped = Wrap(text ?? "");

        _plain.Append(wrapped).Append('\n');

        foreach (var value in Encode(wrapped))
        {
            _buffer.Add(value);
        }

        _buffer.Add((byte)'\n');

        return this;
    }

    /// <summary>A rule across the paper.</summary>
    public EscPos Rule(char character = '-') => Line(new string(character, Width));

    /// <summary>
    /// A label on the left, a value hard against the right.
    /// </summary>
    /// <remarks>
    /// THE VALUE WINS WHEN THE TWO DO NOT FIT. On a receipt the AMOUNT is what
    /// must survive: a truncated description is still recognisable, while a
    /// truncated figure is a different number.
    /// </remarks>
    public EscPos Pair(string left, string right)
    {
        right = (right ?? "").Trim();
        left = (left ?? "").Trim();

        var room = Width - right.Length - 1;

        if (room < 1)
        {
            return Line(right);
        }

        if (left.Length > room)
        {
            left = left[..room];
        }

        return Line(left + new string(' ', Width - left.Length - right.Length) + right);
    }

    /// <summary>An item line: description with its quantity, amount on the right.</summary>
    public EscPos Item(string description, int quantity, string amount) =>
        Pair(
            quantity > 1
                ? string.Format(CultureInfo.InvariantCulture, "{0} x{1}", description, quantity)
                : description,
            amount);

    public EscPos Feed(int lines = 1)
    {
        for (var i = 0; i < Math.Max(1, lines); i++)
        {
            _plain.Append('\n');
            _buffer.Add((byte)'\n');
        }

        return this;
    }

    /// <summary>
    /// Cut the paper.
    /// </summary>
    /// <remarks>
    /// FED FIRST. The cutter sits a few millimetres above the print head, so
    /// cutting immediately slices through the last three lines of the receipt.
    /// </remarks>
    public EscPos Cut(string style = CutCommand.FeedAndCut)
    {
        Feed(4);

        return style switch
        {
            // Function B: feed to the cutter, then a partial cut. The feed
            // parameter is 0 because the four lines above have already done it —
            // asking the printer to feed again would eject a blank receipt's
            // worth of paper per document, which at forty patients a morning is
            // most of a roll.
            CutCommand.FeedAndCut => Control(Gs, 'V', (char)66, (char)0),

            // Function A: a partial cut where the paper now stands.
            CutCommand.Cut => Control(Gs, 'V', (char)1),

            // No cutter. The feed above is the whole instruction: it puts the
            // last line clear of the tear bar.
            _ => this,
        };
    }

    /// <summary>Open the cash drawer, which is wired to the printer's kick port.</summary>
    public EscPos OpenDrawer() => Control(Esc, 'p', (char)0, (char)25, (char)250);

    /// <summary>
    /// The bytes that end a job on a roll: the drawer, the feed and the cut.
    /// </summary>
    /// <remarks>
    /// <para>
    /// NOT PART OF THE DOCUMENT, WHICH IS WHY IT IS BUILT SEPARATELY. A cut and
    /// a drawer kick are instructions to one particular printer, not things the
    /// receipt says: the same document goes to a 58mm printer with no cutter, to
    /// an A4 sheet, into a PDF and onto a screen, and only one of those four
    /// wants them. Rendering them into the document meant every copy carried
    /// them and the settings that were supposed to decide could not.
    /// </para>
    /// <para>
    /// THE DRAWER OPENS BEFORE THE PAPER IS CUT. The printer executes the stream
    /// in order, so putting the kick first means the drawer is open while the
    /// last lines are still printing — the cashier is reaching for change rather
    /// than waiting for the receipt to finish. It is a tenth of a second either
    /// way; it is also the whole difference between the till feeling quick and
    /// feeling slow, forty times a morning.
    /// </para>
    /// </remarks>
    public static byte[] Trailer(bool openDrawer, bool cutPaper, string cutStyle)
    {
        var trailer = new EscPos(Roll80Width);

        if (openDrawer)
        {
            trailer.OpenDrawer();
        }

        if (cutPaper)
        {
            trailer.Cut(cutStyle);
        }

        return trailer.Bytes();
    }

    /// <summary>The stream to send to the printer.</summary>
    public byte[] Bytes() => [.. _buffer];

    /// <summary>
    /// The same document as plain text, for a screen preview and the PDF
    /// fallback (PRN-1, PRN-5).
    /// </summary>
    public string Text() => _plain.ToString();

    /// <summary>The plain rendering, split — what the console shows as a preview.</summary>
    public IReadOnlyList<string> Lines() =>
        _plain.ToString().TrimEnd('\n').Split('\n');

    /// <summary>
    /// Text as bytes a thermal printer will render.
    /// </summary>
    /// <remarks>
    /// FOLDED TO ASCII, WHICH IS A DELIBERATE DIVERGENCE FROM THE CLOUD. The PHP
    /// builder emits UTF-8 straight into the stream and a thermal printer's
    /// default code page is not UTF-8, so an accented name arrives as line
    /// noise. Nothing here can know which code page a particular printer was
    /// shipped with, and asking an operator to configure one is a support call
    /// per till. See <see cref="Ascii.Fold"/> — the page renderer folds the same
    /// way, so a receipt and its A5 reprint spell a name identically.
    /// </remarks>
    private static byte[] Encode(string text) => Encoding.ASCII.GetBytes(Ascii.Fold(text));

    /// <summary>Wrap at the paper's width, breaking on spaces where it can.</summary>
    private string Wrap(string text)
    {
        if (text.Length <= Width)
        {
            return text;
        }

        var lines = new List<string>();
        var line = new StringBuilder();

        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var remaining = word;

            // A single word longer than the paper — a URL, a long identifier.
            // Broken at the margin rather than allowed to wrap wherever the
            // printer decides, which on some firmware is nowhere at all.
            while (remaining.Length > Width)
            {
                if (line.Length > 0)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }

                lines.Add(remaining[..Width]);
                remaining = remaining[Width..];
            }

            if (remaining.Length == 0)
            {
                continue;
            }

            if (line.Length == 0)
            {
                line.Append(remaining);
                continue;
            }

            if (line.Length + 1 + remaining.Length > Width)
            {
                lines.Add(line.ToString());
                line.Clear();
                line.Append(remaining);
                continue;
            }

            line.Append(' ').Append(remaining);
        }

        if (line.Length > 0)
        {
            lines.Add(line.ToString());
        }

        return string.Join("\n", lines);
    }
}

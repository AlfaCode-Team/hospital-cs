using System.Globalization;
using System.Text;

namespace Hospital.Data.Printing;

/// <summary>
/// Folding text to ASCII, for devices that cannot be told which code page to
/// expect.
/// </summary>
/// <remarks>
/// <para>
/// BOTH OUTPUT PATHS NEED THE SAME FOLD, which is the only reason this is its
/// own type. A thermal printer's default code page is not UTF-8, and a PDF
/// literal string is bytes interpreted through the font's encoding — so a
/// patient called Béatrice prints as line noise on the roll and as the wrong
/// glyph on the page. Two private copies of this would be two chances for the
/// receipt and the A5 reprint of it to disagree about her name.
/// </para>
/// <para>
/// AN ACCENT BECOMES ITS BASE LETTER AND EVERYTHING ELSE BECOMES '?'. "Beatrice"
/// is legible and recognisably her; a '?' is visibly wrong, which is what
/// somebody needs to see before handing the paper over. The alternative —
/// dropping the character — produces a name that reads as correct and is not.
/// </para>
/// </remarks>
internal static class Ascii
{
    internal static string Fold(string text)
    {
        if (IsPlain(text))
        {
            return text;
        }

        var folded = new StringBuilder(text.Length);

        // DECOMPOSED FIRST, so 'é' becomes 'e' plus a combining acute and the
        // mark can be dropped on its own. Without the normalisation a
        // precomposed character has no base letter to keep.
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            folded.Append(char.IsAscii(character) ? character : '?');
        }

        return folded.ToString();
    }

    private static bool IsPlain(string text)
    {
        foreach (var character in text)
        {
            if (!char.IsAscii(character))
            {
                return false;
            }
        }

        return true;
    }
}

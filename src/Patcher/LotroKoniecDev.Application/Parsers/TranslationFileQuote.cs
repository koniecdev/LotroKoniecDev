using System.Globalization;
using System.Text;

namespace LotroKoniecDev.Application.Parsers;

/// <summary>
/// Text from the translation file as a warning quotes it (#1716). The file can be any text, so a quote is cut to
/// <see cref="MaxLength"/> characters. These show their code: control characters, Unicode line breaks, and
/// invisible format characters, such as the byte order mark that joining two files leaves in the middle.
/// </summary>
internal static class TranslationFileQuote
{
    private const int MaxLength = 200;

    public static string Of(string text)
    {
        if (text.Length <= MaxLength)
        {
            return ShowHiddenCharacters(text);
        }

        // A cut between the two halves of one character would leave half of it in the log.
        int kept = char.IsSurrogatePair(text, MaxLength - 1) ? MaxLength - 1 : MaxLength;
        return $"{ShowHiddenCharacters(text[..kept])}… (characters cut: {text.Length - kept})";
    }

    /// <summary>
    /// The brackets keep the code apart from the text beside it: the error report finds the player's name only
    /// when no letter and no digit touches it (spec 0020, "Scrubbing").
    /// </summary>
    private static string ShowHiddenCharacters(string text)
    {
        StringBuilder shown = new(text.Length);
        Span<char> encoded = stackalloc char[2];

        foreach (Rune character in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(character) is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator)
            {
                shown.Append($"[U+{character.Value:X4}]");
            }
            else
            {
                shown.Append(encoded[..character.EncodeToUtf16(encoded)]);
            }
        }

        return shown.ToString();
    }
}

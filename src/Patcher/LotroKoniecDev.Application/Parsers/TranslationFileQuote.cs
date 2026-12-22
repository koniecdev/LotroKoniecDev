using System.Text;

namespace LotroKoniecDev.Application.Parsers;

/// <summary>
/// Text from the translation file as a warning quotes it. The file can be any text, so a quote is cut to
/// <see cref="MaxLength"/> characters, and a character that has no visible form or can break a line shows its
/// code (#1716).
/// </summary>
internal static class TranslationFileQuote
{
    internal const int MaxLength = 200;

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

        foreach (char character in text)
        {
            if (char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                shown.Append($"[U+{(int)character:X4}]");
            }
            else
            {
                shown.Append(character);
            }
        }

        return shown.ToString();
    }
}

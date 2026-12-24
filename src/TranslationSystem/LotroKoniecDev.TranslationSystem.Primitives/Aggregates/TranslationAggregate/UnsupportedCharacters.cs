using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

/// <summary>
/// The characters no text of the game uses: every control character except a tab, CR and LF, and the two
/// Unicode separators U+2028 and U+2029. The patcher does not write a row that holds one, so the save takes
/// them out of the Polish (ADR-0043). The editor's warnings and its "unchanged" check use this same copy,
/// and so do the catalog's rows, because PostgreSQL refuses U+0000 in any text (ADR-0086).
/// </summary>
public static class UnsupportedCharacters
{
    private const char VerticalTab = '\u000B';
    private const char FormFeed = '\u000C';
    private const char WordHyphen = '\u001E';
    private const char NextLine = '\u0085';
    private const char LineSeparator = '\u2028';
    private const char ParagraphSeparator = '\u2029';

    public static bool AreIn(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return text.Any(IsUnsupported);
    }

    /// <summary>
    /// A character that stood for something visible gets a stand-in, so the words around it stay apart: a line
    /// break becomes a space, and U+001E, a hyphen in a paste from Word, becomes a hyphen. Any other one is
    /// removed. Null stays null, so the validator still answers a request with no text.
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? RemoveFrom(string? text)
    {
        if (text is null || !AreIn(text))
        {
            return text;
        }

        StringBuilder cleaned = new(text.Length);
        foreach (char character in text)
        {
            if (!IsUnsupported(character))
            {
                cleaned.Append(character);
            }
            else if (StandInFor(character) is { } standIn)
            {
                cleaned.Append(standIn);
            }
        }

        return cleaned.ToString();
    }

    private static bool IsUnsupported(char character) =>
        character is LineSeparator or ParagraphSeparator
        || char.IsControl(character) && character is not ('\t' or '\r' or '\n');

    private static char? StandInFor(char character) =>
        character switch
        {
            VerticalTab or FormFeed or NextLine or LineSeparator or ParagraphSeparator => ' ',
            WordHyphen => '-',
            _ => null
        };
}

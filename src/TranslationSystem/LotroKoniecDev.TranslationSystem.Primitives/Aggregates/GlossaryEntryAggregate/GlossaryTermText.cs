using System.Globalization;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;
using LotroKoniecDev.TranslationSystem.Primitives.Texts;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

/// <summary>
/// How a glossary term and a game text are read before they are compared (spec 0024). The API finds the
/// terms and the website checks the Polish, so both use this one copy.
/// </summary>
public static class GlossaryTermText
{
    /// <summary>The sign that stands for "any words here" in a pattern, such as „Trainer …”.</summary>
    private const char PatternSign = '…';

    /// <summary>The same sign on a keyboard that has no „…”.</summary>
    private const string TypedPatternSign = "...";

    private const string TypedLineBreak = @"\n";
    private const string TypedQuote = @"\q";

    /// <summary>What a phone types for the straight apostrophe of the game's texts.</summary>
    private const char CurlyApostrophe = '’';

    /// <summary>
    /// How every text of an entry is stored: on one line, and with no character that nobody sees, such as a
    /// zero-width space. A paste from a page or a chat can hold one, and no text would ever have a term with it.
    /// No text is an empty one.
    /// </summary>
    public static string Clean(string? text) =>
        OneLineText.From(WithoutInvisible(UnsupportedCharacters.RemoveFrom(text) ?? string.Empty));

    /// <summary>
    /// The game writes a line break and a quote as two typed characters. Without this step the letter of
    /// <c>\nHunter</c> stands right before the name, and the name does not look like a whole word. The marker of
    /// an argument holds words of its own, and the game puts other words in its place.
    /// </summary>
    public static string Flatten(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return OneLineText.From(WithoutInvisible(text)
            .Replace(DatFormatConstants.Placeholder, PatternSign.ToString(), StringComparison.Ordinal)
            .Replace(TypedPatternSign, PatternSign.ToString(), StringComparison.Ordinal)
            .Replace(TypedLineBreak, " ", StringComparison.Ordinal)
            .Replace(TypedQuote, " ", StringComparison.Ordinal)
            .Replace(CurlyApostrophe, '\''));
    }

    /// <summary>
    /// The part of a term that a flat text in lower case must hold. Every glossary row stores it, and its English
    /// is stored flat, so a change of either rule needs a backfill of both columns in the same release (ADR-0090).
    /// </summary>
    public static string LiteralOf(string term)
    {
        ArgumentNullException.ThrowIfNull(term);

        return Flatten(term).Trim(PatternSign, ' ').ToLowerInvariant();
    }

    /// <summary>The letter of a typed <c>\q</c> is no word, because the comparison drops it.</summary>
    public static bool HasWord(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return Flatten(text).Any(char.IsLetterOrDigit);
    }

    private static string WithoutInvisible(string text) =>
        text.Any(IsInvisible) ? string.Concat(text.Where(character => !IsInvisible(character))) : text;

    private static bool IsInvisible(char character) =>
        CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.Format;
}

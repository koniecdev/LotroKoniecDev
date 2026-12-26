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

    private const string TypedLineBreak = @"\n";
    private const string TypedQuote = @"\q";

    /// <summary>
    /// The game writes a line break and a quote as two typed characters. Without this step the letter of
    /// <c>\nHunter</c> stands right before the name, and the name does not look like a whole word.
    /// </summary>
    public static string Flatten(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return OneLineText.From(text
            .Replace(TypedLineBreak, " ", StringComparison.Ordinal)
            .Replace(TypedQuote, " ", StringComparison.Ordinal));
    }

    /// <summary>
    /// The part of a term that a text must hold. Every glossary row stores it, so a change of this rule needs
    /// a backfill of that column in the same release (ADR-0090).
    /// </summary>
    public static string LiteralOf(string term)
    {
        ArgumentNullException.ThrowIfNull(term);

        return term.Trim(PatternSign, ' ').ToLowerInvariant();
    }

    public static bool HasWord(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return text.Any(char.IsLetterOrDigit);
    }
}

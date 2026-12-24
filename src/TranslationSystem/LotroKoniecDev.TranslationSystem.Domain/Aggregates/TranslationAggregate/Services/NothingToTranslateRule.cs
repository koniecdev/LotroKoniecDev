using System.Text.RegularExpressions;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

/// <summary>
/// Which English texts need no Polish (#1421; wiki <c>Mechanizm-diff</c>, "Wiersze bez niczego do
/// tłumaczenia"): a text with no letter in it, and a note the game's developers left for themselves. A text
/// it misses only stays on the translators' list, so it stays strict.
/// </summary>
public static partial class NothingToTranslateRule
{
    private const string ToBeDoneNote = "TBD";
    private const string ObjectiveNote = "This is your objective description.";

    public static bool Matches(string englishText)
    {
        ArgumentNullException.ThrowIfNull(englishText);

        return IsDeveloperNote(englishText) || HasNoLetter(englishText);
    }

    private static bool IsDeveloperNote(string englishText) =>
        englishText is ToBeDoneNote or ObjectiveNote || DoNotTranslateNote().IsMatch(englishText);

    /// <summary>
    /// One pass takes out all three tokens, so taking one out can never build another one out of the text
    /// around it.
    /// </summary>
    private static bool HasNoLetter(string englishText) =>
        !NonTextToken().Replace(englishText, string.Empty).Any(char.IsLetter);

    /// <summary>The word DNT ("do not translate") at the very start, also after one apostrophe.</summary>
    [GeneratedRegex(@"\A'?DNT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DoNotTranslateNote();

    /// <summary>
    /// A placeholder, a grammar mark such as <c>[ps]</c>, or the game's line break: the two typed characters
    /// <c>\n</c>, never a real line feed (ADR-0039).
    /// </summary>
    [GeneratedRegex(DatFormatConstants.Placeholder + @"|\[[A-Za-z]{1,3}\]|\\n", RegexOptions.CultureInvariant)]
    private static partial Regex NonTextToken();
}

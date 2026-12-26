using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// Decides which glossary terms an English text really holds (spec 0024): whole words, with an English plural
/// allowed at the end, and the longer term wins where two overlap.
/// </summary>
internal static class GlossaryTermMatcher
{
    private static readonly string[] AllowedEndings = ["", "s", "es"];

    /// <param name="flatText">The English after <c>GlossaryTermText.Flatten</c>, in lower case.</param>
    /// <param name="candidates">Entries that are not removed.</param>
    /// <returns>The entries in the order their terms come in the text.</returns>
    public static IReadOnlyList<GlossaryEntryReadModel> FindIn(
        string flatText,
        IReadOnlyCollection<GlossaryEntryReadModel> candidates)
    {
        ArgumentNullException.ThrowIfNull(flatText);
        ArgumentNullException.ThrowIfNull(candidates);

        IEnumerable<Match> longestFirst = candidates
            .Select(candidate => candidate.MatchText)
            .Distinct(StringComparer.Ordinal)
            .SelectMany(matchText => MatchesOf(matchText, flatText))
            .OrderByDescending(match => match.End - match.Start)
            .ThenByDescending(match => match.MatchText.Length)
            .ThenBy(match => match.Start);

        List<Match> taken = [];
        foreach (Match match in longestFirst)
        {
            if (taken.All(other => match.End <= other.Start || match.Start >= other.End))
            {
                taken.Add(match);
            }
        }

        Dictionary<string, int> firstPlaces = taken
            .GroupBy(match => match.MatchText, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Min(match => match.Start), StringComparer.Ordinal);

        return
        [
            .. candidates
                .Where(candidate => firstPlaces.ContainsKey(candidate.MatchText))
                .OrderBy(candidate => firstPlaces[candidate.MatchText])
                .ThenBy(candidate => candidate.PolishTerm, StringComparer.Ordinal)
        ];
    }

    private static IEnumerable<Match> MatchesOf(string matchText, string flatText)
    {
        int start = flatText.IndexOf(matchText, StringComparison.Ordinal);
        while (start >= 0)
        {
            if ((start is 0 || !char.IsLetterOrDigit(flatText[start - 1]))
                && FindEnd(flatText, start + matchText.Length) is { } end)
            {
                yield return new Match(matchText, start, end);
            }

            start = flatText.IndexOf(matchText, start + 1, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Where the word ends after the term, or null when the term is only the start of a longer word.
    /// </summary>
    private static int? FindEnd(string flatText, int termEnd)
    {
        foreach (string ending in AllowedEndings)
        {
            int end = termEnd + ending.Length;
            if (string.CompareOrdinal(flatText, termEnd, ending, 0, ending.Length) is 0
                && (end >= flatText.Length || !char.IsLetterOrDigit(flatText[end])))
            {
                return end;
            }
        }

        return null;
    }

    private readonly record struct Match(string MatchText, int Start, int End);
}

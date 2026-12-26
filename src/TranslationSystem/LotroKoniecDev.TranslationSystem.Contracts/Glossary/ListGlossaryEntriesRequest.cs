using System.Globalization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;

namespace LotroKoniecDev.TranslationSystem.Contracts.Glossary;

/// <summary>
/// The glossary's query options (#1478). <see cref="Search"/> looks in the English, the Polish, the other
/// Polish forms and the note. In the English a curly apostrophe and three dots count as the game's own signs.
/// </summary>
public sealed record ListGlossaryEntriesRequest(
    string? Search = null,
    int Page = ListGlossaryEntriesRequest.FirstPage,
    int PageSize = ListGlossaryEntriesRequest.DefaultPageSize)
{
    public const int FirstPage = 1;
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 100;

    public int Page { get; } = Math.Max(Page, FirstPage);

    public int PageSize { get; } = Math.Clamp(PageSize, 1, MaxPageSize);

    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters() => ToQueryParameters(Page);

    /// <summary>
    /// The same options for another page; the paging links use it.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters(int page)
    {
        List<KeyValuePair<string, string?>> parameters = [];

        if (!string.IsNullOrWhiteSpace(Search))
        {
            parameters.Add(QueryParameter.Of(nameof(Search), Search));
        }

        parameters.Add(QueryParameter.Of(nameof(Page), page.ToString(CultureInfo.InvariantCulture)));
        parameters.Add(QueryParameter.Of(nameof(PageSize), PageSize.ToString(CultureInfo.InvariantCulture)));

        return parameters;
    }
}

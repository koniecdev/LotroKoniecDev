using System.Globalization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The query options of the catalog list (spec 0008, #1478). Without a <see cref="Kind"/> the API lists the
/// quests. <see cref="Category"/> is the whole name of a category, as an entry of the list carries it, and
/// <see cref="Zone"/> the name of a zone from the start page, with or without its accents. <see cref="Search"/> is a
/// part of the entry's name. <see cref="Sort"/> takes <c>name</c>, <c>level</c>, <c>category</c> and <c>progress</c>,
/// such as <c>progress:desc,name</c>.
/// </summary>
public sealed record ListCatalogEntriesRequest(
    string? Kind = null,
    string? Category = null,
    string? Zone = null,
    string? Search = null,
    CatalogEntryProgressFilter? Progress = null,
    string? Sort = null,
    int Page = ListCatalogEntriesRequest.FirstPage,
    int PageSize = ListCatalogEntriesRequest.DefaultPageSize)
{
    public const int FirstPage = 1;
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    public int Page { get; } = Math.Max(Page, FirstPage);

    public int PageSize { get; } = Math.Clamp(PageSize, 1, MaxPageSize);

    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters() => ToQueryParameters(Page);

    /// <summary>
    /// The same options for another page; the paging links use it. A blank filter is left out.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string?>> ToQueryParameters(int page)
    {
        List<KeyValuePair<string, string?>> parameters = [];

        if (!string.IsNullOrWhiteSpace(Kind))
        {
            parameters.Add(QueryParameter.Of(nameof(Kind), Kind));
        }

        if (!string.IsNullOrWhiteSpace(Category))
        {
            parameters.Add(QueryParameter.Of(nameof(Category), Category));
        }

        if (!string.IsNullOrWhiteSpace(Zone))
        {
            parameters.Add(QueryParameter.Of(nameof(Zone), Zone));
        }

        if (!string.IsNullOrWhiteSpace(Search))
        {
            parameters.Add(QueryParameter.Of(nameof(Search), Search));
        }

        if (Progress is { } progress)
        {
            parameters.Add(QueryParameter.Of(nameof(Progress), progress.ToString()));
        }

        if (!string.IsNullOrWhiteSpace(Sort))
        {
            parameters.Add(QueryParameter.Of(nameof(Sort), Sort));
        }

        parameters.Add(QueryParameter.Of(nameof(Page), page.ToString(CultureInfo.InvariantCulture)));
        parameters.Add(QueryParameter.Of(nameof(PageSize), PageSize.ToString(CultureInfo.InvariantCulture)));

        return parameters;
    }
}

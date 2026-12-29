using LotroKoniecDev.Hateoas.Abstractions;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// One row of the catalog list (spec 0008): the header and the progress of the entry that its <c>self</c> link
/// names.
/// </summary>
/// <param name="Kind">Plain text. A client shows a kind it does not know as it is.</param>
/// <param name="Level">
/// Below zero it is a code, not a level: <c>-1</c> is the level of the character, <c>-2</c> the level of the
/// skirmish.
/// </param>
public sealed record CatalogEntryListItemResponse(
    int Did,
    string Kind,
    string Name,
    string? Category,
    int? Level,
    CatalogEntryProgressResponse Progress) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}

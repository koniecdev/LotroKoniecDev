using LotroKoniecDev.Hateoas.Abstractions;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// One game object with its texts (spec 0008): first the texts that LOTRO Companion names for it, in their
/// order, then the other texts of its own file, with the role <c>Other</c> (#1895). An item starts with its name,
/// with the role <c>FoundName</c> (#374). The kind and the DID together name the entry, because two kinds can share a
/// DID (ADR-0086).
/// </summary>
/// <param name="Kind">Plain text. A client shows a kind it does not know as it is.</param>
/// <param name="Level">
/// Below zero it is a code, not a level: <c>-1</c> is the level of the character, <c>-2</c> the level of the
/// skirmish.
/// </param>
public sealed record CatalogEntryDetailResponse(
    int Did,
    string Kind,
    string Name,
    string? Category,
    int? Level,
    CatalogEntryProgressResponse Progress,
    IReadOnlyList<CatalogTextSlotResponse> Slots) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}

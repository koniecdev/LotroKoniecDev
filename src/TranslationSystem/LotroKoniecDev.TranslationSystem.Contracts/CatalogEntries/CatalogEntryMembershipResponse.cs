using LotroKoniecDev.Hateoas.Abstractions;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// One place where a catalog entry uses a translation's text (spec 0008). An entry that uses the text in two
/// places gives two memberships. An entry that does not name the text but has it in its own file gives one,
/// with the role <c>Other</c>, as long as no import removed the text (#1895). So does the name of an item, with the
/// role <c>FoundName</c> (#374).
/// </summary>
/// <param name="ObjectiveIndex">The objective the text belongs to. <c>null</c> when it belongs to none.</param>
public sealed record CatalogEntryMembershipResponse(
    int Did,
    string Kind,
    string Name,
    string Role,
    int? ObjectiveIndex) : ILinksResponse
{
    public IReadOnlyCollection<LinkDto> Links { get; set; } = [];
}

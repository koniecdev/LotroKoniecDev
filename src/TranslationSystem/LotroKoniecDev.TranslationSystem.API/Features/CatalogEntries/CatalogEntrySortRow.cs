using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// What the catalog list sorts by. The members are properties, because EF Core cannot sort by a member of a
/// positional record after a <c>Select</c>.
/// </summary>
internal sealed record CatalogEntrySortRow
{
    public required CatalogEntryReadModel Entry { get; init; }

    /// <summary>
    /// From 0 to 1. It is <c>null</c> when nobody counted, and then the list never sorts by it.
    /// </summary>
    public required double? ApprovedShare { get; init; }
}

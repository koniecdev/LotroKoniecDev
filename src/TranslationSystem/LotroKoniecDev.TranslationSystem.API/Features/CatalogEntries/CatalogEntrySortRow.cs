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
    /// Always <c>null</c>: SQL does not know the progress, and EF Core leaves this key out of the order. The rows then
    /// go through <see cref="CatalogEntryListOrder.SortByProgress"/>.
    /// </summary>
    public required double? ApprovedShare { get; init; }
}

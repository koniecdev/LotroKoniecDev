using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// One group of the start page of the catalog with its rows, both in the order of the page (spec 0008). A group
/// with no rows is left out.
/// </summary>
public sealed record CatalogCategoryGroupResponse(
    CatalogCategoryGroup Group,
    IReadOnlyList<CatalogCategoryRowResponse> Rows);

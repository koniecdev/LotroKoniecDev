namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

/// <summary>
/// The level ranges that the zones of the catalog stand under, in the order of the page (spec 0008). Never stored,
/// like <see cref="CatalogCategoryGroup"/>.
/// </summary>
public enum CatalogLevelRange
{
    UpTo50,
    UpTo65,
    UpTo95,
    UpTo105,
    UpTo129,
    UpTo139,
    From140
}

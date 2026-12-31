namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

/// <summary>
/// A group on the start page of the catalog, in the order of the page (spec 0008). It is worked out on every read
/// and never stored, so there is no <c>Unset</c> (ADR-0086). A website older than the API fails on a name it does
/// not know, for the seconds of a deploy.
/// </summary>
public enum CatalogCategoryGroup
{
    Zones,
    Story,
    Instances,
    Missions,
    ClassesAndRaces,
    Factions,
    Crafting,
    Festivals,
    PvP,
    Other
}

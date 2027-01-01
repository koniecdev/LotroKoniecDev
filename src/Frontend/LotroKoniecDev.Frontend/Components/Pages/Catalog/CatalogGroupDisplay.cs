using System.Globalization;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// The Polish texts of the catalog's start page, and the ids of its places. The API sends only keys and numbers
/// (ADR-0044).
/// </summary>
internal static class CatalogGroupDisplay
{
    public static string Label(CatalogCategoryGroup group) => group switch
    {
        CatalogCategoryGroup.Zones => "Krainy",
        CatalogCategoryGroup.Story => "Fabuła",
        CatalogCategoryGroup.Instances => "Instancje i rajdy",
        CatalogCategoryGroup.Missions => "Misje i potyczki",
        CatalogCategoryGroup.ClassesAndRaces => "Klasy i rasy",
        CatalogCategoryGroup.Factions => "Frakcje",
        CatalogCategoryGroup.Crafting => "Rzemiosło",
        CatalogCategoryGroup.Festivals => "Festyny",
        CatalogCategoryGroup.PvP => "PvP",
        CatalogCategoryGroup.Other => "Pozostałe",
        _ => group.ToString()
    };

    /// <param name="range">Null for the zones with no level.</param>
    public static string Label(CatalogLevelRange? range) => range switch
    {
        CatalogLevelRange.UpTo50 => "Poziom 1–50",
        CatalogLevelRange.UpTo65 => "Poziom 51–65",
        CatalogLevelRange.UpTo95 => "Poziom 66–95",
        CatalogLevelRange.UpTo105 => "Poziom 96–105",
        CatalogLevelRange.UpTo129 => "Poziom 106–129",
        CatalogLevelRange.UpTo139 => "Poziom 130–139",
        CatalogLevelRange.From140 => "Od poziomu 140",
        null => "Bez poziomu",
        _ => range.Value.ToString()
    };

    /// <summary>The lands a level range covers, as a help for the reader. No rule reads them.</summary>
    public static string? Lands(CatalogLevelRange? range) => range switch
    {
        CatalogLevelRange.UpTo50 => "Eriador",
        CatalogLevelRange.UpTo65 => "Moria, Lothlórien, Mirkwood",
        CatalogLevelRange.UpTo95 => "Dunland, Rohan",
        CatalogLevelRange.UpTo105 => "Gondor",
        CatalogLevelRange.UpTo129 => "Mordor, Dale, Vales of Anduin",
        CatalogLevelRange.UpTo139 => "Elderslade, Gundabad",
        CatalogLevelRange.From140 => "King's Gondor, Umbar, Harad, Draugardh",
        _ => null
    };

    /// <summary>Null for a row with no fixed level.</summary>
    public static string? Levels(CatalogCategoryRowResponse row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return (row.LowestLevel, row.HighestLevel) switch
        {
            ({ } lowest, { } highest) when lowest != highest =>
                string.Create(CultureInfo.InvariantCulture, $"poziom {lowest}–{highest}"),
            ({ } level, _) => string.Create(CultureInfo.InvariantCulture, $"poziom {level}"),
            _ => null
        };
    }

    /// <summary>
    /// The place a link on „Panel” scrolls to. Made from the key and not from the label: Blazor's script looks for
    /// the id as it stands in the address, where a Polish letter is encoded.
    /// </summary>
    public static string ElementId(CatalogCategoryGroup group) => $"group-{group}";

    /// <param name="range">Null for the zones with no level.</param>
    public static string ElementId(CatalogLevelRange? range) => range is { } known ? $"range-{known}" : "range-none";
}

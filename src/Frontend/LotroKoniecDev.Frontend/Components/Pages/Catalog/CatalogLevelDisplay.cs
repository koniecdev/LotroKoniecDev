using System.Globalization;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

internal static class CatalogLevelDisplay
{
    public const string None = "—";

    /// <summary>A level below zero is a code of the game's quest file, not a level (spec 0008).</summary>
    public static string Text(int? level) => level switch
    {
        >= 0 => level.Value.ToString(CultureInfo.InvariantCulture),
        -1 => "poziom postaci",
        -2 => "poziom potyczki",
        _ => None
    };
}

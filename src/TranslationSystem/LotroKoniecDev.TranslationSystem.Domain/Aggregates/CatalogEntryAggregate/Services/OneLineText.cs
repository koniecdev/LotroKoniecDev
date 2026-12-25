namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

internal static class OneLineText
{
    /// <summary>
    /// Some names in the game hold a line break. A page shows it as a space, so a search for the name as
    /// the page shows it must find a space too.
    /// </summary>
    public static string From(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

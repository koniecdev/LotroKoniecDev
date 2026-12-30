namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// One entry of the whole list, with every value the list sorts by except the progress.
/// </summary>
internal sealed record CatalogEntryListRow(int Did, string? Category, int? Level, string Name);

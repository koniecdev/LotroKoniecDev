namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// What <see cref="CatalogProgressSnapshot"/> holds. One count gives both: per entry for the progress filter and
/// sort of the list, and per category for the start page (#1974). An entry with no category is only in the first.
/// </summary>
internal sealed record CatalogProgressNumbers(
    IReadOnlyDictionary<(string Kind, int Did), CatalogEntryCounts> ByEntry,
    IReadOnlyDictionary<(string Kind, string Category), CatalogEntryCounts> ByCategory);

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The entries of one kind in a row of the start page (spec 0008).
/// </summary>
/// <param name="Category">
/// The value of the list's <c>category</c> filter. Null on a zone: ask with <c>zone</c> and the name of the row.
/// </param>
/// <param name="Approved">
/// The approved texts of these entries together. It can be a few seconds behind an approval (ADR-0021).
/// </param>
/// <param name="TotalSlots">
/// All texts to translate. Zero when there are none, or when nobody counted them yet, right after an import.
/// </param>
public sealed record CatalogCategoryNumbersResponse(
    string Kind,
    string? Category,
    int Entries,
    int Approved,
    int TotalSlots);

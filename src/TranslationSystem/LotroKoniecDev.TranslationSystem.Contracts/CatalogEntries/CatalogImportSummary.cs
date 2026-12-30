namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// What an import of LOTRO Companion files stored (spec 0008). <paramref name="PerKind"/> has only the kinds
/// that the upload brought; every other kind keeps its data. <paramref name="Warnings"/> are notices, not
/// errors, such as records that were left out.
/// </summary>
public sealed record CatalogImportSummary(
    string DatasetLabel,
    IReadOnlyCollection<CatalogKindImportSummary> PerKind,
    IReadOnlyCollection<CatalogImportWarning> Warnings);

/// <param name="Kind">Plain text, because a client can meet a kind it does not know (ADR-0086 §7).</param>
/// <param name="MatchedSlots">Slots whose text is a live translation row at the time of the import.</param>
/// <param name="DanglingSlots">
/// Slots with no live row. Some are normal, because the files and our export can come from different game
/// versions.
/// </param>
public sealed record CatalogKindImportSummary(
    string Kind,
    int Entries,
    int Slots,
    int MatchedSlots,
    int DanglingSlots);

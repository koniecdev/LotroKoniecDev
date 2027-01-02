namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// The progress of one catalog entry (spec 0008). It counts slots, the <c>Other</c> ones too, so a row that two
/// slots of the entry share counts twice. A slot whose row has nothing to translate is in no counter (#1421), so
/// <see cref="TotalSlots"/> plus <see cref="MissingSlots"/> can be less than the number of slots, and
/// <see cref="TotalSlots"/> can be 0.
/// </summary>
/// <param name="TotalSlots">The sum of the four status counters.</param>
/// <param name="MissingSlots">
/// The slots with no live row. They are in no other counter. An <c>Other</c> and a <c>FoundName</c> slot are never one
/// of them.
/// </param>
public sealed record CatalogEntryProgressResponse(
    int TotalSlots,
    int Approved,
    int Draft,
    int NeedsReview,
    int Untranslated,
    int MissingSlots);

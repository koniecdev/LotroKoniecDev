using LotroKoniecDev.TranslationSystem.Contracts.Translations;

namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// One text of a catalog entry (spec 0008). <see cref="Translation"/> is the item the translation list returns
/// for the same row, and <c>null</c> when we have no live row for this text: it is missing, or an import
/// removed it. The role <c>Other</c> marks a text of the entry's own file that LOTRO Companion does not name.
/// Nobody knows its place in the quest, so those come last (#1895). The role <c>FoundName</c> marks the name of an
/// item, which the import found by its key. It comes first, and only while it has a live row (#374).
/// </summary>
/// <param name="ObjectiveIndex">The objective the text belongs to. <c>null</c> when it belongs to none.</param>
public sealed record CatalogTextSlotResponse(
    int SortOrder,
    string Role,
    int? ObjectiveIndex,
    int FileId,
    long GossipId,
    TranslationListItemResponse? Translation);

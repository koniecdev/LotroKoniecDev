using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// What one record of a file says about its entry. The entry itself is built after the whole file is read, because
/// the name text of an item depends on the other items of its game file.
/// </summary>
/// <param name="Texts">At least one, in the order of the file.</param>
internal sealed record CompanionRecord(
    CatalogEntryDid Did,
    CatalogEntryName Name,
    CatalogEntryCategory? Category,
    int? Level,
    IReadOnlyList<CatalogText> Texts);

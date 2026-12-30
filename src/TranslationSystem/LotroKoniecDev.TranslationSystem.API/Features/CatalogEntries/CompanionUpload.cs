using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// What one uploaded zip brings: at least one kind, and at least one entry for each of them.
/// </summary>
internal sealed record CompanionUpload(
    IReadOnlyList<CompanionKindUpload> Kinds,
    IReadOnlyList<CatalogImportWarning> Warnings);

/// <param name="SlotCount">The texts of all entries together.</param>
internal sealed record CompanionKindUpload(
    CatalogKind Kind,
    IReadOnlyList<CatalogEntry> Entries,
    int SlotCount);

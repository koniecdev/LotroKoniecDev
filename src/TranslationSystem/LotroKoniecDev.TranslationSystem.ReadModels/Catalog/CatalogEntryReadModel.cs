using LotroKoniecDev.TranslationSystem.Primitives.Catalog;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Catalog;

/// <remarks>
/// <c>Kind</c> is text, so a kind this release does not know cannot fail the read (ADR-0086 §7).
/// </remarks>
public sealed record CatalogEntryReadModel(
    CatalogEntryId Id,
    int Did,
    string Kind,
    string Name,
    string? Category,
    int? Level);

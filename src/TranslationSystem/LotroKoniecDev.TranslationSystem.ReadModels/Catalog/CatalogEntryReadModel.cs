using LotroKoniecDev.TranslationSystem.Primitives.Catalog;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Catalog;

public sealed record CatalogEntryReadModel(
    CatalogEntryId Id,
    int Did,
    string Kind,
    string Name,
    string? Category,
    int? Level);

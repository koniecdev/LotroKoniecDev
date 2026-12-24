using LotroKoniecDev.TranslationSystem.Primitives.Catalog;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Catalog;

public sealed record CatalogTextSlotReadModel(
    Guid Id,
    CatalogEntryId EntryId,
    string Role,
    int? ObjectiveIndex,
    int SortOrder,
    int FileId,
    long GossipId);

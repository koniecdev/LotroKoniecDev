using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;

public sealed record CatalogTextSlotReadModel(
    CatalogTextSlotId Id,
    CatalogEntryId EntryId,
    string Role,
    int? ObjectiveIndex,
    int SortOrder,
    int FileId,
    long GossipId)
{
    public CatalogEntryReadModel? Entry { get; init; }
}

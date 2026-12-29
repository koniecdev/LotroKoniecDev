using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;

/// <remarks>
/// <c>Kind</c> is text, so a kind this release does not know cannot fail the read (ADR-0086 §7).
/// </remarks>
public sealed record CatalogEntryReadModel(
    CatalogEntryId Id,
    int Did,
    string Kind,
    string Name,
    string? Category,
    int? Level)
{
    public ICollection<CatalogTextSlotReadModel>? TextSlots { get; init; }
}

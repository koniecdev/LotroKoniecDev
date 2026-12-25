using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

/// <summary>
/// One text of a new <see cref="CatalogEntry"/>. It carries no order: its place in the list is the order.
/// <see cref="ObjectiveIndex"/> is the number that the source file gives the objective, kept as it is.
/// </summary>
public sealed record CatalogText(CatalogTextRole Role, int? ObjectiveIndex, FragmentKey FragmentKey);

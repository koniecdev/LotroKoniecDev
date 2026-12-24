using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

/// <summary>
/// One text of a new <see cref="CatalogEntry"/>. It carries no order: its place in the list is the order.
/// </summary>
public sealed record CatalogText(CatalogTextRole Role, int? ObjectiveIndex, FragmentKey FragmentKey);

using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CompanionDatasetAggregate;

public sealed record CompanionDatasetReadModel(
    CompanionDatasetId Id,
    string Label,
    DateTimeOffset ImportedAt,
    TranslatorId ImportedById)
{
    /// <summary>
    /// Not a constructor parameter, because EF cannot bind a list stored as JSON to one.
    /// </summary>
    public List<CompanionKindCountsReadModel> PerKind { get; init; } = [];
}

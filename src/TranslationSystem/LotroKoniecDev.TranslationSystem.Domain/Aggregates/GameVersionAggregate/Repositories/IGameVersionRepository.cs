using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Repositories;

public interface IGameVersionRepository : IRepository<GameVersion, GameVersionId>
{
    /// <summary>
    /// The whole registry, in no order: one row per game update. <see cref="GameVersion.Create"/> and
    /// <see cref="GameVersion.Renumber"/> check a number against all of it (ADR-0089).
    /// </summary>
    Task<IReadOnlyList<GameVersion>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The versions an import supersedes: not processed yet, with a lower number than
    /// <paramref name="version"/> (spec 0001, ADR-0089).
    /// </summary>
    Task<IReadOnlyList<GameVersion>> GetUnprocessedOlderThanAsync(
        LotroNotationVersion version,
        CancellationToken cancellationToken);
}

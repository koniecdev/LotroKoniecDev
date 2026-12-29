using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Repositories;

/// <summary>
/// Only what an import needs, and no load, so it does not extend <c>IRepository</c>: a row with a kind this
/// release does not know would make a load fail (ADR-0086).
/// </summary>
public interface ICompanionDatasetRepository
{
    void Insert(CompanionDataset dataset);

    Task<bool> ExistsAsync(CompanionDatasetId id, CancellationToken cancellationToken);

    /// <summary>
    /// Makes imports run one after the other, so the last commit wins (ADR-0086 §2). It needs an open
    /// transaction, and the next import waits until that transaction ends.
    /// </summary>
    Task WaitForOtherImportsAsync(CancellationToken cancellationToken);
}

using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;

/// <summary>
/// Every load returns the whole aggregate, the row with its waiting and its live proposal, except
/// <see cref="GetByIdsWithoutProposalsAsync"/> (ADR-0078).
/// </summary>
public interface ITranslationRepository : IRepository<Translation, TranslationId>
{
    /// <summary>
    /// Hashes each row as it streams and drops the strings, so memory stays flat whatever the catalog
    /// size (spec 0006). A full scan, but admin-only and about once per game update.
    /// </summary>
    IAsyncEnumerable<StoredSourceDigest> StreamSourceDigestsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<Translation>> GetByIdsAsync(IReadOnlyList<TranslationId> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Tracked rows without their proposals, for the import: it never reads a proposal, and its chunks
    /// must not carry them. A method that needs a proposal throws on such a row (ADR-0078). Callers keep
    /// chunks small (<c>ImportSettings.ApplyChunkSize</c>) and clear the change tracker between them
    /// (spec 0006).
    /// </summary>
    Task<IReadOnlyList<Translation>> GetByIdsWithoutProposalsAsync(
        IReadOnlyList<TranslationId> ids,
        CancellationToken cancellationToken);

    Task<Maybe<Translation>> GetByFragmentKeyAsync(FragmentKey fragmentKey, CancellationToken cancellationToken);

    /// <summary>
    /// The live rows with no Polish whose source equals <paramref name="source"/> (text and both args
    /// columns), <paramref name="exceptId"/> left out. Tracked, for the copy into identical rows (#1587).
    /// </summary>
    Task<IReadOnlyList<Translation>> GetEmptyRowsWithSourceAsync(
        TranslationSource source,
        TranslationId exceptId,
        CancellationToken cancellationToken);

    /// <summary>
    /// The number of rows <see cref="GetEmptyRowsWithSourceAsync"/> would load, without loading them.
    /// </summary>
    Task<int> CountEmptyRowsWithSourceAsync(
        TranslationSource source,
        TranslationId exceptId,
        CancellationToken cancellationToken);

    void InsertRange(IEnumerable<Translation> translations);

    /// <summary>
    /// Counts introduction, source change and removal pointers (spec 0001).
    /// </summary>
    Task<bool> AnyReferencesGameVersionAsync(GameVersionId gameVersionId, CancellationToken cancellationToken);
}

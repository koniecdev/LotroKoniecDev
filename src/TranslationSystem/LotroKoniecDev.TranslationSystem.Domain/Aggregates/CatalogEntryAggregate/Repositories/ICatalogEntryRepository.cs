using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Repositories;

/// <summary>
/// Only what an import needs, and no load, so it does not extend <c>IRepository</c>: a row with a kind this
/// release does not know would make a load fail (ADR-0086).
/// </summary>
public interface ICatalogEntryRepository
{
    void InsertRange(IEnumerable<CatalogEntry> entries);

    /// <summary>
    /// Runs at once, without the unit of work. The text slots go away with their entries.
    /// </summary>
    Task DeleteByKindAsync(CatalogKind kind, CancellationToken cancellationToken);

    /// <summary>
    /// The text slots of the kind whose text is a live translation row, also a row with nothing to translate.
    /// It sees the rows that the open transaction already saved.
    /// </summary>
    Task<int> CountMatchedSlotsAsync(CatalogKind kind, CancellationToken cancellationToken);

    /// <summary>
    /// Updates the notes from which the database chooses a fast way to read the entries and their texts. Without
    /// it, the list is slow until the database updates them itself, about a minute after an import (#1966). It
    /// belongs in the import's transaction, so nobody reads the new rows without their statistics (ADR-0086).
    /// </summary>
    Task RefreshQueryPlannerStatisticsAsync(CancellationToken cancellationToken);
}

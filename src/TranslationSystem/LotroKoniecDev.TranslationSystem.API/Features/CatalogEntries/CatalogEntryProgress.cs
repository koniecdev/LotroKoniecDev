using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The counters of a catalog entry (spec 0008), in memory for one entry and in SQL for a list. The two copies
/// follow one rule, and <c>ListCatalogEntriesTests</c> compares their numbers.
/// </summary>
internal static class CatalogEntryProgress
{
    /// <param name="slotStatuses">
    /// One item per slot: the status of its live row, or <c>null</c> when it has none.
    /// </param>
    public static CatalogEntryProgressResponse Of(IReadOnlyCollection<TranslationStatus?> slotStatuses)
    {
        int approved = slotStatuses.Count(status => status is TranslationStatus.Approved);
        int draft = slotStatuses.Count(status => status is TranslationStatus.Draft);
        int needsReview = slotStatuses.Count(status => status is TranslationStatus.NeedsReview);
        int untranslated = slotStatuses.Count(status => status is TranslationStatus.Untranslated);

        return new CatalogEntryProgressResponse(
            TotalSlots: approved + draft + needsReview + untranslated,
            approved,
            draft,
            needsReview,
            untranslated,
            MissingSlots: slotStatuses.Count(status => status is null));
    }

    /// <summary>
    /// Counts every text of <paramref name="entries"/>, so the cost grows with their number: 3 to 6 s for all quests
    /// and deeds on a quarter of a CPU (#1968), 5 to 11 s with the items (#374). A request narrows them before the
    /// call, because PostgreSQL does not push a filter on the result down into the count. Only
    /// <see cref="CatalogProgressSnapshot"/> counts all of them.
    /// </summary>
    public static IQueryable<CatalogEntryProgressRow> CountedIn(
        IApplicationReadDbContext readDbContext,
        IQueryable<CatalogEntryReadModel> entries)
    {
        string foundNameRole = CatalogEntryTexts.FoundNameRole;

        // A left join, because a named text may have no live row, and that is what "missing" counts. A name that we
        // found ourselves is never missing. An entry always has another stored text, so it stays in the count.
        var namedTexts = entries
            .SelectMany(entry => entry.TextSlots!)
            .LeftJoin(
                readDbContext.Translations.Where(translation => translation.RemovedInVersion == null),
                slot => new { slot.FileId, slot.GossipId },
                translation => new { translation.FileId, translation.GossipId },
                (slot, translation) => new
                {
                    slot.EntryId,
                    slot.Role,
                    Status = translation == null ? (TranslationStatus?)null : translation.Status
                })
            .Where(text => text.Status != null || text.Role != foundNameRole)
            .Select(text => new { text.EntryId, text.Status });

        var otherTexts = CatalogEntryTexts.OthersIn(readDbContext)
            .Where(other => entries.Any(entry => entry.Id == other.Entry.Id))
            .Select(other => new { EntryId = other.Entry.Id, Status = (TranslationStatus?)other.Translation.Status });

        return namedTexts
            .Concat(otherTexts)
            .GroupBy(text => text.EntryId)
            .Select(texts => new
            {
                EntryId = texts.Key,
                Approved = texts.Count(text => text.Status == TranslationStatus.Approved),
                Draft = texts.Count(text => text.Status == TranslationStatus.Draft),
                NeedsReview = texts.Count(text => text.Status == TranslationStatus.NeedsReview),
                Untranslated = texts.Count(text => text.Status == TranslationStatus.Untranslated),
                MissingSlots = texts.Count(text => text.Status == null)
            })
            .Join(
                entries,
                counts => counts.EntryId,
                entry => entry.Id,
                (counts, entry) => new CatalogEntryProgressRow
                {
                    Entry = entry,
                    TotalSlots = counts.Approved + counts.Draft + counts.NeedsReview + counts.Untranslated,
                    Approved = counts.Approved,
                    Draft = counts.Draft,
                    NeedsReview = counts.NeedsReview,
                    Untranslated = counts.Untranslated,
                    MissingSlots = counts.MissingSlots
                });
    }
}

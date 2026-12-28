using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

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
}

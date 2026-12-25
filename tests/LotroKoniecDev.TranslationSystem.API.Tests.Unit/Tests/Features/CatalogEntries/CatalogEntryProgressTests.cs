using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class CatalogEntryProgressTests
{
    [Fact]
    public void Of_SlotsInEveryState_ShouldCountEachInItsOwnCounter()
    {
        // Arrange: a different number of each, so two swapped counters show.
        TranslationStatus?[] slotStatuses =
        [
            TranslationStatus.Approved,
            .. Enumerable.Repeat<TranslationStatus?>(TranslationStatus.Draft, 2),
            .. Enumerable.Repeat<TranslationStatus?>(TranslationStatus.NeedsReview, 3),
            .. Enumerable.Repeat<TranslationStatus?>(TranslationStatus.Untranslated, 4),
            .. Enumerable.Repeat<TranslationStatus?>(TranslationStatus.NothingToTranslate, 5),
            .. Enumerable.Repeat<TranslationStatus?>(null, 6)
        ];

        // Act
        CatalogEntryProgressResponse progress = CatalogEntryProgress.Of(slotStatuses);

        // Assert
        progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 10, Approved: 1, Draft: 2, NeedsReview: 3, Untranslated: 4, MissingSlots: 6));
    }

    [Fact]
    public void Of_EveryStatusOnce_ShouldLeaveOnlyNothingToTranslateOutOfTheTotal()
    {
        // Arrange: from the enum, so a new status that no counter takes fails here.
        TranslationStatus?[] slotStatuses =
        [
            .. Enum.GetValues<TranslationStatus>()
                .Where(status => status is not TranslationStatus.Unset)
                .Select(status => (TranslationStatus?)status)
        ];

        // Act
        CatalogEntryProgressResponse progress = CatalogEntryProgress.Of(slotStatuses);

        // Assert
        progress.TotalSlots.ShouldBe(slotStatuses.Length - 1);
    }

    [Fact]
    public void Of_OnlySlotsWithNothingToTranslate_ShouldCountNothing()
    {
        CatalogEntryProgressResponse progress = CatalogEntryProgress.Of([TranslationStatus.NothingToTranslate]);

        progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 0, Approved: 0, Draft: 0, NeedsReview: 0, Untranslated: 0, MissingSlots: 0));
    }
}

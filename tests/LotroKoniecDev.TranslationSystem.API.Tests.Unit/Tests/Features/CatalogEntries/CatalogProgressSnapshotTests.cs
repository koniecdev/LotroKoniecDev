using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

/// <summary>
/// What it holds. The rules about one count at a time are in <c>HeldSnapshot</c>, and <c>PublicProgressSnapshotTests</c>
/// checks them.
/// </summary>
public sealed class CatalogProgressSnapshotTests
{
    [Fact]
    public async Task GetAsync_EntriesOfEveryKind_ShouldHoldTheApprovedCountAndTheTotalByKindAndDid()
    {
        // Arrange: the quest and the first deed share a DID.
        CatalogProgressSnapshot snapshot = CatalogProgressTestData.CreateSnapshot(() => CatalogProgressTestData.CatalogOf(
            ("Quest", 1,
            [
                TranslationStatus.Approved, TranslationStatus.Draft, TranslationStatus.NeedsReview,
                TranslationStatus.Untranslated, TranslationStatus.NothingToTranslate, null
            ]),
            ("Deed", 1, [TranslationStatus.Approved, TranslationStatus.Approved]),
            ("Deed", 2, [TranslationStatus.NothingToTranslate, null])));

        // Act
        IReadOnlyDictionary<(string Kind, int Did), CatalogEntryCounts> held =
            await snapshot.GetAsync(CancellationToken.None);

        // Assert
        held.ShouldBe(
            new Dictionary<(string Kind, int Did), CatalogEntryCounts>
            {
                [("Quest", 1)] = new(Approved: 1, TotalSlots: 4),
                [("Deed", 1)] = new(Approved: 2, TotalSlots: 2),
                [("Deed", 2)] = new(Approved: 0, TotalSlots: 0)
            },
            ignoreOrder: true);
    }

    [Fact]
    public async Task RefreshAsync_WhenAnEntryIsGone_ShouldHoldOnlyTheNewEntries()
    {
        // Arrange
        int counts = 0;
        CatalogProgressSnapshot snapshot = CatalogProgressTestData.CreateSnapshot(
            () => CatalogProgressTestData.CatalogOf(("Quest", ++counts, [TranslationStatus.Approved])));
        await snapshot.GetAsync(CancellationToken.None);

        // Act
        await snapshot.RefreshAsync(CancellationToken.None);

        // Assert
        (await snapshot.GetAsync(CancellationToken.None)).Keys.ShouldBe([("Quest", 2)]);
    }

    [Fact]
    public async Task RefreshAsync_WhenTheCountFails_ShouldKeepTheLastGoodNumbers()
    {
        // Arrange
        int counts = 0;
        CatalogProgressSnapshot snapshot = CatalogProgressTestData.CreateSnapshot(() =>
            ++counts == 1
                ? CatalogProgressTestData.QuestWith(approvedTexts: 1)
                : throw new InvalidOperationException("The database is down."));
        await snapshot.GetAsync(CancellationToken.None);

        // Act
        await Should.ThrowAsync<InvalidOperationException>(snapshot.RefreshAsync(CancellationToken.None));

        // Assert
        (await snapshot.GetAsync(CancellationToken.None))[("Quest", 1)].Approved.ShouldBe(1);
        counts.ShouldBe(2);
    }

    [Fact]
    public async Task GetAsync_WhenTheCallerLeavesDuringTheCount_ShouldStillHoldTheNumbers()
    {
        // Arrange
        int counts = 0;
        using CancellationTokenSource callerLeaves = new();
        CatalogProgressSnapshot snapshot = CatalogProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            callerLeaves.Cancel();
            return CatalogProgressTestData.QuestWith(approvedTexts: 1);
        });

        // Act
        await snapshot.GetAsync(callerLeaves.Token);

        // Assert
        (await snapshot.GetAsync(CancellationToken.None)).ShouldHaveSingleItem();
        counts.ShouldBe(1);
    }
}

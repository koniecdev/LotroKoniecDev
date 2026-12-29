using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Progress;

/// <summary>
/// Each count opens the catalog once, right before its queries. So a test acts "in the middle of a count"
/// from there, with no timing.
/// </summary>
public sealed class PublicProgressSnapshotTests
{
    [Fact]
    public async Task GetAsync_AfterTheFirstCount_ShouldReturnTheHeldNumbersWithoutCountingAgain()
    {
        // Arrange
        int counts = 0;
        PublicProgressSnapshot snapshot = PublicProgressTestData.CreateSnapshot(
            () => PublicProgressTestData.CatalogOf(approvedRows: ++counts));

        // Act
        PublicProgressResponse first = await snapshot.GetAsync(CancellationToken.None);
        PublicProgressResponse second = await snapshot.GetAsync(CancellationToken.None);

        // Assert
        first.Total.ShouldBe(1);
        second.ShouldBe(first);
        counts.ShouldBe(1);
    }

    [Fact]
    public async Task GetAsync_WhenACrowdComesDuringTheFirstCount_ShouldGiveEveryoneThatOneCount()
    {
        // Arrange
        int counts = 0;
        List<Task<PublicProgressResponse>> crowd = [];
        PublicProgressSnapshot? snapshot = null;
        snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 1)
            {
                crowd.AddRange(Enumerable.Range(0, 5).Select(_ => snapshot!.GetAsync(CancellationToken.None)));
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });

        // Act
        PublicProgressResponse first = await snapshot.GetAsync(CancellationToken.None);
        PublicProgressResponse[] others = await Task.WhenAll(crowd);

        // Assert
        counts.ShouldBe(1);
        others.Length.ShouldBe(5);
        others.ShouldAllBe(progress => progress == first);
    }

    [Fact]
    public async Task GetAsync_DuringARefresh_ShouldReturnTheOldNumbersAtOnce()
    {
        // Arrange
        int counts = 0;
        Task<PublicProgressResponse>? visitor = null;
        bool answeredAtOnce = false;
        PublicProgressSnapshot? snapshot = null;
        snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 2)
            {
                visitor = snapshot!.GetAsync(CancellationToken.None);
                answeredAtOnce = visitor.IsCompletedSuccessfully;
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });
        await snapshot.GetAsync(CancellationToken.None);

        // Act
        await snapshot.RefreshAsync(CancellationToken.None);

        // Assert
        answeredAtOnce.ShouldBeTrue();
        (await visitor.ShouldNotBeNull()).Total.ShouldBe(1);
        (await snapshot.GetAsync(CancellationToken.None)).Total.ShouldBe(2);
    }

    [Fact]
    public async Task RefreshAsync_WhenAVisitorBeganToCountBeforeTheCommit_ShouldKeepTheNewerNumbers()
    {
        // Arrange: the visitor's count reads the old catalog, and the refresh comes while it still runs.
        int counts = 0;
        Task? refresh = null;
        PublicProgressSnapshot? snapshot = null;
        snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts > 1)
            {
                return PublicProgressTestData.CatalogOf(approvedRows: 2);
            }

            refresh = snapshot!.RefreshAsync(CancellationToken.None);
            return PublicProgressTestData.CatalogOf(approvedRows: 1);
        });

        // Act
        PublicProgressResponse visitor = await snapshot.GetAsync(CancellationToken.None);
        await refresh.ShouldNotBeNull();

        // Assert
        visitor.Total.ShouldBe(1);
        (await snapshot.GetAsync(CancellationToken.None)).Total.ShouldBe(2);
    }

    [Fact]
    public async Task GetAsync_WhenTheVisitorLeavesDuringTheCount_ShouldStillHoldTheNumbers()
    {
        // Arrange
        int counts = 0;
        using CancellationTokenSource visitorLeaves = new();
        PublicProgressSnapshot snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            visitorLeaves.Cancel();
            return PublicProgressTestData.CatalogOf(approvedRows: ++counts);
        });

        // Act
        await snapshot.GetAsync(visitorLeaves.Token);

        // Assert
        (await snapshot.GetAsync(CancellationToken.None)).Total.ShouldBe(1);
        counts.ShouldBe(1);
    }

    [Fact]
    public async Task GetAsync_WhenAWaitingVisitorLeaves_ShouldStopTheWaitOnly()
    {
        // Arrange
        int counts = 0;
        using CancellationTokenSource visitorLeaves = new();
        Task<PublicProgressResponse>? waiting = null;
        PublicProgressSnapshot? snapshot = null;
        snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 1)
            {
                waiting = snapshot!.GetAsync(visitorLeaves.Token);
                visitorLeaves.Cancel();
                // The wait ends on another thread. If this count ended first, the visitor would get its numbers.
                SpinWait.SpinUntil(() => waiting.IsCompleted, TimeSpan.FromSeconds(10)).ShouldBeTrue();
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });

        // Act
        PublicProgressResponse first = await snapshot.GetAsync(CancellationToken.None);

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(waiting.ShouldNotBeNull());
        (await snapshot.GetAsync(CancellationToken.None)).ShouldBe(first);
        counts.ShouldBe(1);
    }

    [Fact]
    public async Task GetAsync_WhenTheHostHasStopped_ShouldStopTheCount()
    {
        // Arrange
        using CancellationTokenSource applicationStopped = new();
        PublicProgressSnapshot snapshot = PublicProgressTestData.CreateSnapshot(
            () =>
            {
                applicationStopped.Cancel();
                return PublicProgressTestData.CatalogOf(approvedRows: 1);
            },
            applicationStopped.Token);

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(snapshot.GetAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RefreshAsync_WhenItsTokenIsCancelledDuringTheCount_ShouldStopAndKeepTheOldNumbers()
    {
        // Arrange
        int counts = 0;
        using CancellationTokenSource workerStops = new();
        PublicProgressSnapshot snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 2)
            {
                workerStops.Cancel();
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });
        PublicProgressResponse held = await snapshot.GetAsync(CancellationToken.None);

        // Act
        await Should.ThrowAsync<OperationCanceledException>(snapshot.RefreshAsync(workerStops.Token));

        // Assert
        (await snapshot.GetAsync(CancellationToken.None)).ShouldBe(held);
        counts.ShouldBe(2);
    }

    [Fact]
    public async Task RefreshAsync_WhenItsTokenIsCancelledDuringTheWait_ShouldStopWithoutCounting()
    {
        // Arrange: the host stops while the worker waits for a visitor's count.
        int counts = 0;
        using CancellationTokenSource workerStops = new();
        Task? waiting = null;
        PublicProgressSnapshot? snapshot = null;
        snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            if (counts == 1)
            {
                waiting = snapshot!.RefreshAsync(workerStops.Token);
                workerStops.Cancel();
                // The wait ends on another thread. If this count ended first, the refresh would begin its own.
                SpinWait.SpinUntil(() => waiting.IsCompleted, TimeSpan.FromSeconds(10)).ShouldBeTrue();
            }

            return PublicProgressTestData.CatalogOf(approvedRows: counts);
        });

        // Act
        PublicProgressResponse visitor = await snapshot.GetAsync(CancellationToken.None);

        // Assert
        await Should.ThrowAsync<OperationCanceledException>(waiting.ShouldNotBeNull());
        visitor.Total.ShouldBe(1);
        counts.ShouldBe(1);
    }

    [Fact]
    public async Task GetAsync_WhenTheFirstCountFails_ShouldHoldNothingAndLetTheNextVisitorCount()
    {
        // Arrange
        int counts = 0;
        PublicProgressSnapshot snapshot = PublicProgressTestData.CreateSnapshot(() =>
        {
            counts++;
            return counts == 1
                ? throw new InvalidOperationException("The database is down.")
                : PublicProgressTestData.CatalogOf(approvedRows: 3);
        });

        // Act
        await Should.ThrowAsync<InvalidOperationException>(snapshot.GetAsync(CancellationToken.None));
        PublicProgressResponse next = await snapshot.GetAsync(CancellationToken.None);

        // Assert
        next.Total.ShouldBe(3);
    }

    [Fact]
    public async Task GetAsync_AfterClear_ShouldCountAgain()
    {
        // Arrange
        int counts = 0;
        PublicProgressSnapshot snapshot = PublicProgressTestData.CreateSnapshot(
            () => PublicProgressTestData.CatalogOf(approvedRows: ++counts));
        await snapshot.GetAsync(CancellationToken.None);

        // Act
        snapshot.Clear();

        // Assert
        (await snapshot.GetAsync(CancellationToken.None)).Total.ShouldBe(2);
    }
}

using Avalonia.Threading;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>A wait that ends with no error lets a test go on and fail somewhere else (#1861).</summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class TestWaitTests
{
    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task WaitUntil_TheConditionNeverComesTrue_ThrowsWithTheConditionAndTheLimit()
    {
        // Arrange
        List<string> openWindows = [];

        // Act
        TimeoutException error = await Should.ThrowAsync<TimeoutException>(
            () => WaitUntil(() => openWindows.Count > 0, TimeSpan.FromMilliseconds(50)));

        // Assert
        error.Message.ShouldBe("The test waited 0.05 s for: () => openWindows.Count > 0");
    }

    [Fact]
    public async Task WaitUntil_TheConditionComesTrueAfterAFewReads_ReadsItNoMore()
    {
        // Arrange
        int reads = 0;

        // Act
        await WaitUntil(() => ++reads == 3);

        // Assert
        reads.ShouldBe(3);
    }

    [Fact]
    public async Task WaitUntil_TheConditionIsTrueAtTheEndOfTheLimit_DoesNotThrow()
    {
        // Act, Assert
        await Should.NotThrowAsync(() => WaitUntil(() => true, TimeSpan.Zero));
    }

    [Fact]
    public async Task WaitUntil_OnTheUiThread_RunsWhatWasPostedBeforeItReturns()
    {
        // Act
        bool ran = await _fixture.Session.Dispatch(
            async () =>
            {
                bool postRan = false;
                Dispatcher.UIThread.Post(() => postRan = true);
                await WaitUntil(() => true);
                return postRan;
            },
            CancellationToken.None);

        // Assert
        ran.ShouldBeTrue();
    }

    [Fact]
    public async Task WaitUntil_OffTheUiThread_LeavesTheDispatcherAlone()
    {
        // Act
        bool ran = await _fixture.Session.Dispatch(
            () =>
            {
                bool postRan = false;
                Dispatcher.UIThread.Post(() => postRan = true);

                // A blocking wait keeps the UI thread here, so only the wait itself could run the post.
                Task.Run(() => WaitUntil(() => true)).GetAwaiter().GetResult();
                return postRan;
            },
            CancellationToken.None);

        // Assert
        ran.ShouldBeFalse();
    }

    public TestWaitTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }
}

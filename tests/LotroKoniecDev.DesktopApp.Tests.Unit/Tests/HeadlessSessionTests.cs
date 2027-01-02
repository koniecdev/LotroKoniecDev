using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>A test of this suite sees a failure only when the session awaits the whole action (#1689).</summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class HeadlessSessionTests
{
    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task Dispatch_AnAsyncActionWithNoValueThatThrowsAfterItsFirstAwait_Throws()
    {
        // Arrange
        InvalidOperationException bug = new("The app failed after the first await.");

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => _fixture.Session.Dispatch(
                async () =>
                {
                    await Task.Yield();
                    throw bug;
                },
                CancellationToken.None));

        // Assert
        thrown.ShouldBeSameAs(bug);
    }

    public HeadlessSessionTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }
}

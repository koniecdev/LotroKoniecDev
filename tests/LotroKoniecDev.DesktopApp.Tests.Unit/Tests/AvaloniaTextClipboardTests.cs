using Avalonia.Controls;
using Avalonia.Input.Platform;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The real clipboard adapter. The headless platform's clipboard lives in memory, so that the text outlives the
/// app is checked on Windows by hand, and here only that the adapter asks for it.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class AvaloniaTextClipboardTests
{
    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task SetTextAsync_InTheHeadlessAppWithNoDesktopLifetime_SaysNo()
    {
        bool copied = await _fixture.Session.Dispatch(
            async () => await new AvaloniaTextClipboard().SetTextAsync("a report"), CancellationToken.None);

        copied.ShouldBeFalse();
    }

    [Fact]
    public async Task SetTextAsync_WithAWindowOpen_PutsTheTextOnTheClipboard()
    {
        (bool Copied, string? Text) state = await _fixture.Session.Dispatch(
            async () =>
            {
                Window window = new();
                window.Show();
                try
                {
                    bool copied = await new AvaloniaTextClipboard(() => window.Clipboard).SetTextAsync("zażółć\n\ngęślą");
                    return (copied, await window.Clipboard!.TryGetTextAsync());
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        state.Copied.ShouldBeTrue();
        state.Text.ShouldBe("zażółć\n\ngęślą");
    }

    [Fact]
    public async Task SetTextAsync_AnyText_IsHandedOverToWindowsSoItOutlivesTheApp()
    {
        // Arrange: nothing in the answer tells whether the text stays once the app closes.
        IClipboard clipboard = Substitute.For<IClipboard>();

        // Act
        await new AvaloniaTextClipboard(() => clipboard).SetTextAsync("a report");

        // Assert
        Received.InOrder(() =>
        {
            clipboard.SetDataAsync(Arg.Any<Avalonia.Input.IAsyncDataTransfer?>());
            clipboard.FlushAsync();
        });
    }

    public AvaloniaTextClipboardTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }
}

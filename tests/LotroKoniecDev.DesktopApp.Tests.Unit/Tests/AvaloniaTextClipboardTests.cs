using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The real clipboard adapter on the headless platform, whose clipboard lives in memory.</summary>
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
    public async Task SetTextAsync_WithNoWindowOpen_SaysNo()
    {
        bool copied = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                desktop.MainWindow.Returns((Window?)null);
                return await new AvaloniaTextClipboard(() => desktop).SetTextAsync("a report");
            },
            CancellationToken.None);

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
                    IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                    desktop.MainWindow.Returns(window);
                    bool copied = await new AvaloniaTextClipboard(() => desktop).SetTextAsync("zażółć\n\ngęślą");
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
    public async Task CopyAsync_AnyText_IsHandedOverToWindowsAfterItIsWritten()
    {
        // Arrange: the answer is the same with no hand-over, and the headless clipboard needs none.
        IClipboard clipboard = Substitute.For<IClipboard>();

        // Act
        await AvaloniaTextClipboard.CopyAsync(clipboard, "a report");

        // Assert
        Received.InOrder(() =>
        {
            clipboard.SetDataAsync(Arg.Any<IAsyncDataTransfer?>());
            clipboard.FlushAsync();
        });
    }

    public AvaloniaTextClipboardTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }
}

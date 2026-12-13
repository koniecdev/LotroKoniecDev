using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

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
            async () => await new AvaloniaTextClipboard(NullLogger<AvaloniaTextClipboard>.Instance).SetTextAsync("a report"), CancellationToken.None);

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
                return await Clipboard(desktop).SetTextAsync("a report");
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
                    bool copied = await Clipboard(desktop).SetTextAsync("zażółć\n\ngęślą");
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
        await Clipboard(desktop: null).CopyAsync(clipboard, "a report");

        // Assert
        Received.InOrder(() =>
        {
            clipboard.SetDataAsync(Arg.Any<IAsyncDataTransfer?>());
            clipboard.FlushAsync();
        });
    }

    [Fact]
    public async Task CopyAsync_WindowsDoesNotTakeTheTextOver_IsStillACopyAndLogsItAsInformation()
    {
        // Arrange: the text is written, so the player can paste it, and "not copied" would be false.
        using CapturingLoggerFactory loggerFactory = new();
        COMException busy = new("CLIPBRD_E_CANT_OPEN");
        IClipboard clipboard = Substitute.For<IClipboard>();
        clipboard.FlushAsync().Returns(Task.FromException(busy));
        AvaloniaTextClipboard sut = new(() => null, loggerFactory.CreateLogger<AvaloniaTextClipboard>());

        // Act
        await sut.CopyAsync(clipboard, "a report");

        // Assert
        CapturingLoggerFactory.LogEntry entry = loggerFactory.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Exception.ShouldBe(busy);
    }

    [Fact]
    public async Task CopyAsync_TheTextCannotBeWritten_Throws()
    {
        // Arrange
        COMException busy = new("CLIPBRD_E_CANT_OPEN");
        IClipboard clipboard = Substitute.For<IClipboard>();
        clipboard.SetDataAsync(Arg.Any<IAsyncDataTransfer?>()).Returns(Task.FromException(busy));

        // Act
        Exception? thrown = await Record.ExceptionAsync(() => Clipboard(desktop: null).CopyAsync(clipboard, "a report"));

        // Assert
        thrown.ShouldBe(busy);
    }

    public AvaloniaTextClipboardTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static AvaloniaTextClipboard Clipboard(IClassicDesktopStyleApplicationLifetime? desktop) =>
        new(() => desktop, NullLogger<AvaloniaTextClipboard>.Instance);
}

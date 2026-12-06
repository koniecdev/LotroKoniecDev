using Avalonia.Controls;
using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.Tests.Infrastructure.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The shutdown hold on a real, hidden Avalonia window (#42): what the window answers to Windows'
/// end-of-session question and which reason it carries. The adapter swallows every failure, so only
/// these tests see a hold that never ends. What Windows' own screen draws is checked by hand.
/// </summary>
[Collection(AvaloniaWin32Collection.Name)]
public sealed class WindowsSessionEndHoldTests
{
    private const string Reason = "Trwa nakładanie spolszczenia";

    private readonly AvaloniaWin32Fixture _fixture;

    [Fact]
    public void Begin_WithAMainWindow_MakesItRefuseTheSessionEndWithTheReason()
    {
        (bool AllowsBefore, bool AllowsDuring, string? ReasonDuring) window = _fixture.Run(() =>
        {
            // Arrange
            IntPtr handle = NewMainWindow();
            WindowsSessionEndHold sut = new(NullLogger<WindowsSessionEndHold>.Instance);
            bool allowsBefore = SessionEndProbe.AllowsSessionEnd(handle);

            // Act
            sut.Begin(Reason);
            (bool Allows, string? Reason) during = (SessionEndProbe.AllowsSessionEnd(handle), SessionEndProbe.ShownReason(handle));
            sut.End();

            return (allowsBefore, during.Allows, during.Reason);
        });

        // Assert
        window.AllowsBefore.ShouldBeTrue();
        window.AllowsDuring.ShouldBeFalse();
        window.ReasonDuring.ShouldBe(Reason);
    }

    [Fact]
    public void End_AfterARun_LetsTheSessionEndAndClearsTheReason()
    {
        (bool Allows, string? Reason) window = _fixture.Run(() =>
        {
            // Arrange
            IntPtr handle = NewMainWindow();
            WindowsSessionEndHold sut = new(NullLogger<WindowsSessionEndHold>.Instance);
            sut.Begin(Reason);

            // Act
            sut.End();

            return (SessionEndProbe.AllowsSessionEnd(handle), SessionEndProbe.ShownReason(handle));
        });

        // Assert: a hold left on would block every later shutdown and log-off of the PC.
        window.Allows.ShouldBeTrue();
        window.Reason.ShouldBeNull();
    }

    [Fact]
    public void Begin_ASecondRun_HoldsAgainWithTheReason()
    {
        (bool Allows, string? Reason) window = _fixture.Run(() =>
        {
            // Arrange
            IntPtr handle = NewMainWindow();
            WindowsSessionEndHold sut = new(NullLogger<WindowsSessionEndHold>.Instance);
            sut.Begin(Reason);
            sut.End();

            // Act
            sut.Begin(Reason);
            (bool Allows, string? Reason) during = (SessionEndProbe.AllowsSessionEnd(handle), SessionEndProbe.ShownReason(handle));
            sut.End();

            return during;
        });

        // Assert
        window.Allows.ShouldBeFalse();
        window.Reason.ShouldBe(Reason);
    }

    [Fact]
    public void BeginAndEnd_WithNoMainWindow_LogAWarningAndDoNotThrow()
    {
        // Arrange: a hold that cannot be set must never fail the run or keep the busy gate.
        using CapturingLoggerFactory loggerFactory = new();
        WindowsSessionEndHold sut = new(new Logger<WindowsSessionEndHold>(loggerFactory));

        // Act
        Exception? thrown = _fixture.Run(() =>
        {
            _fixture.Lifetime.MainWindow = null;
            return Record.Exception(() =>
            {
                sut.Begin(Reason);
                sut.End();
            });
        });

        // Assert
        thrown.ShouldBeNull();
        loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
    }

    public WindowsSessionEndHoldTests(AvaloniaWin32Fixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>A fresh window for each test, so no test sees another's hook. It is never shown.</summary>
    private IntPtr NewMainWindow()
    {
        Window window = new();
        _fixture.Lifetime.MainWindow = window;
        return window.TryGetPlatformHandle()!.Handle;
    }
}

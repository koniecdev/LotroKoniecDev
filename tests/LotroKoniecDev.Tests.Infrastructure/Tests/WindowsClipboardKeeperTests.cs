using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The call to Windows, as the app's real container gives it. No test copies a text, because that would replace
/// what the person at this computer copied. That the text outlives the app is checked by hand.
/// </summary>
public sealed class WindowsClipboardKeeperTests
{
    [Fact]
    public void KeepAfterExit_AnAppThatCopiedNothing_LogsNothing()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider(
            services => services.AddSingleton(loggerFactory.CreateLogger<WindowsClipboardKeeper>()));
        IClipboardKeeper sut = serviceProvider.GetRequiredService<IClipboardKeeper>();

        // Act
        sut.KeepAfterExit();

        // Assert: this is how the app ends almost every time. A Warning would mean that Windows has no such call.
        loggerFactory.Entries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(unchecked((int)0x80004005))]
    public void Keep_TheTextIsKeptOrThereIsNone_LogsNothing(int answer)
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        WindowsClipboardKeeper sut = new(loggerFactory.CreateLogger<WindowsClipboardKeeper>());

        // Act
        sut.Keep(() => answer);

        // Assert
        loggerFactory.Entries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(unchecked((int)0x800401D0), "800401D0")]
    [InlineData(unchecked((int)0x800401D4), "800401D4")]
    public void Keep_AnotherProgramHoldsTheClipboard_LogsTheAnswerAsInformation(int answer, string logged)
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        WindowsClipboardKeeper sut = new(loggerFactory.CreateLogger<WindowsClipboardKeeper>());

        // Act
        sut.Keep(() => answer);

        // Assert
        CapturingLoggerFactory.LogEntry entry = loggerFactory.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldContain(logged);
    }

    [Fact]
    public void Keep_WindowsHasNoSuchCall_LogsAWarningAndDoesNotThrow()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        WindowsClipboardKeeper sut = new(loggerFactory.CreateLogger<WindowsClipboardKeeper>());
        EntryPointNotFoundException missing = new("OleFlushClipboard");

        // Act
        sut.Keep(() => throw missing);

        // Assert
        CapturingLoggerFactory.LogEntry entry = loggerFactory.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Exception.ShouldBe(missing);
    }
}

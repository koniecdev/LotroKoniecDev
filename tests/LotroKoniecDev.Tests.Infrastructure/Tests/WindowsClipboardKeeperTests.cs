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
    public void KeepAfterExit_AnAppThatCopiedNothing_ReachesWindowsAndDoesNotThrow()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider(
            services => services.AddSingleton(loggerFactory.CreateLogger<WindowsClipboardKeeper>()));
        IClipboardKeeper sut = serviceProvider.GetRequiredService<IClipboardKeeper>();

        // Act
        sut.KeepAfterExit();

        // Assert: a Warning would mean that Windows has no such call.
        loggerFactory.Entries.ShouldNotContain(entry => entry.Level == LogLevel.Warning);
    }
}

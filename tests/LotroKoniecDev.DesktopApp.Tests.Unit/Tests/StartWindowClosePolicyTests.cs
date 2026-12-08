using Avalonia.Controls;
using LotroKoniecDev.DesktopApp.Presentation.Start;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The player's close does nothing while the update checks, downloads or starts the installer (owner
/// decision of 2026-12-08 on #1679); a Windows shutdown and the installer's close always pass.
/// </summary>
public sealed class StartWindowClosePolicyTests
{
    [Theory]
    [InlineData(StartPhase.Checking)]
    [InlineData(StartPhase.Downloading)]
    [InlineData(StartPhase.StartingInstaller)]
    public void Refuses_ThePlayersCloseWhileTheUpdateWorks_IsRefused(StartPhase phase)
    {
        StartWindowClosePolicy.Refuses(phase, WindowCloseReason.WindowClosing, isProgrammatic: false).ShouldBeTrue();
    }

    [Theory]
    [InlineData(StartPhase.WaitingForInstaller)]
    [InlineData(StartPhase.Finished)]
    public void Refuses_ThePlayersCloseWhileTheInstallerRunsOrAfterTheStart_IsLetThrough(StartPhase phase)
    {
        // A stuck installer never traps the player in the start window.
        StartWindowClosePolicy.Refuses(phase, WindowCloseReason.WindowClosing, isProgrammatic: false).ShouldBeFalse();
    }

    [Theory]
    [InlineData(StartPhase.Checking, WindowCloseReason.ApplicationShutdown)]
    [InlineData(StartPhase.Downloading, WindowCloseReason.ApplicationShutdown)]
    [InlineData(StartPhase.StartingInstaller, WindowCloseReason.ApplicationShutdown)]
    [InlineData(StartPhase.Downloading, WindowCloseReason.OSShutdown)]
    [InlineData(StartPhase.Downloading, WindowCloseReason.OwnerWindowClosing)]
    [InlineData(StartPhase.Downloading, WindowCloseReason.Undefined)]
    public void Refuses_AWindowsShutdownLogOffOrInstallerClose_IsNeverRefused(StartPhase phase, WindowCloseReason reason)
    {
        StartWindowClosePolicy.Refuses(phase, reason, isProgrammatic: false).ShouldBeFalse();
    }

    [Theory]
    [InlineData(StartPhase.Checking)]
    [InlineData(StartPhase.Downloading)]
    [InlineData(StartPhase.StartingInstaller)]
    public void Refuses_TheAppsOwnClose_IsNeverRefused(StartPhase phase)
    {
        StartWindowClosePolicy.Refuses(phase, WindowCloseReason.WindowClosing, isProgrammatic: true).ShouldBeFalse();
    }
}

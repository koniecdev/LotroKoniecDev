using Avalonia.Controls;

namespace LotroKoniecDev.DesktopApp.Presentation.Start;

/// <summary>
/// Which closes the start window refuses. Only the player's own close (Alt+F4, the taskbar's close) is
/// refused, and only while the update checks, downloads or starts the installer (owner decision of
/// 2026-12-08 on #1679). A Windows shutdown, a log-off and the installer's close come as an application
/// or OS shutdown, so they always pass.
/// </summary>
public static class StartWindowClosePolicy
{
    public static bool Refuses(StartPhase phase, WindowCloseReason reason, bool isProgrammatic) =>
        reason == WindowCloseReason.WindowClosing
        && !isProgrammatic
        && phase is StartPhase.Checking or StartPhase.Downloading or StartPhase.StartingInstaller;
}

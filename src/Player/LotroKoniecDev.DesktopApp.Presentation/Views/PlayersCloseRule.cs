using Avalonia.Controls;

namespace LotroKoniecDev.DesktopApp.Presentation.Views;

/// <summary>
/// Tells the player's own close of a window (Alt+F4, its X, the taskbar's close) from every other one. A window
/// may hold back only the player's: a Windows shutdown, a log-off and the installer's close must always pass.
/// </summary>
internal static class PlayersCloseRule
{
    public static bool IsByThePlayer(WindowClosingEventArgs e) =>
        e is { CloseReason: WindowCloseReason.WindowClosing, IsProgrammatic: false };
}

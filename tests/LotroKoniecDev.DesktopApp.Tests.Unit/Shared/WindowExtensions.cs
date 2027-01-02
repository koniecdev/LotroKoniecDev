using Avalonia.Controls;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

internal static class WindowExtensions
{
    /// <summary>
    /// The main window asks its view model before it closes, and a run that is still going refuses. A test that
    /// fails during a run must close the window too, because the session is shared.
    /// </summary>
    public static void ForceClose(this Window window)
    {
        window.DataContext = null;
        window.Close();
    }
}

using System.Reflection;
using Avalonia.Controls;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary>
/// What Windows' close message (Alt+F4, the window's X, the taskbar's close) calls: the platform hands it to
/// this private handler with <see cref="WindowCloseReason.WindowClosing"/>, as a close that is not the app's
/// own. A Windows shutdown comes the same way with another reason. The headless platform has no such message, so
/// a test calls the handler.
/// </summary>
internal static class PlayersClose
{
    private static readonly MethodInfo? PlatformCloseHandler =
        typeof(Window).GetMethod("HandleClosing", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(WindowCloseReason)]);

    public static void Request(Window window, WindowCloseReason reason = WindowCloseReason.WindowClosing)
    {
        if (PlatformCloseHandler is null)
        {
            throw new InvalidOperationException("Avalonia renamed the handler of the platform's close; find its new name.");
        }

        PlatformCloseHandler.Invoke(window, [reason]);
    }
}

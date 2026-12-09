using System.Runtime.InteropServices;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>
/// Sends a window the message Alt+F4 and the taskbar's close send. A call on the window's own thread
/// reaches its window procedure directly, with no message loop.
/// </summary>
internal static partial class WindowCloseProbe
{
    private const uint CloseMessage = 0x0010;

    public static void RequestClose(IntPtr window) => SendMessageW(window, CloseMessage, IntPtr.Zero, IntPtr.Zero);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}

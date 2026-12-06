using System.Runtime.InteropServices;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>
/// Asks a window what Windows asks it before a shutdown or log-off, and reads the reason it set. A
/// call on the window's own thread reaches its window procedure directly, with no message loop.
/// </summary>
internal static partial class SessionEndProbe
{
    private const uint QueryEndSessionMessage = 0x0011;

    private const int ReasonBufferLength = 256;

    /// <returns><c>true</c> when the window lets the session end.</returns>
    public static bool AllowsSessionEnd(IntPtr window) =>
        SendMessageW(window, QueryEndSessionMessage, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero;

    /// <returns>The reason the window set, or <c>null</c> when it set none.</returns>
    public static unsafe string? ShownReason(IntPtr window)
    {
        char* buffer = stackalloc char[ReasonBufferLength];
        uint length = ReasonBufferLength;
        return ShutdownBlockReasonQuery(window, buffer, ref length)
            ? new string(buffer, 0, (int)length).TrimEnd('\0')
            : null;
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool ShutdownBlockReasonQuery(IntPtr window, char* buffer, ref uint length);
}

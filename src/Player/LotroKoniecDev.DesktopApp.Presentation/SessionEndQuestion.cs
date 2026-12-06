namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// The main window's answer to Windows' question whether the session may end. It sits here, away from
/// the exe's native code, so it is tested on any OS.
/// </summary>
public static class SessionEndQuestion
{
    /// <summary><c>WM_QUERYENDSESSION</c>: Windows asks every top-level window before a shutdown or log-off.</summary>
    public const uint QueryEndSessionMessage = 0x0011;

    /// <summary>
    /// A handled message answers 0, which holds the end. Avalonia already says no from a hidden window
    /// of its own, but Microsoft ties the shown reason to the window that says no, so the main window
    /// says it too.
    /// </summary>
    public static bool Holds(uint message, bool isHolding) => isHolding && message == QueryEndSessionMessage;
}

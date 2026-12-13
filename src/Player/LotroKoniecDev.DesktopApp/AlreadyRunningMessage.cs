namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// The second copy's message, shown before Avalonia starts, so that copy touches nothing else. The
/// caption differs from the app's window title, so the release smoke test can tell this box from the
/// app (.github/workflows/desktop-release.yml).
/// </summary>
internal static class AlreadyRunningMessage
{
    internal const string Caption = "LOTRO po Polsku już działa";

    internal const string Text =
        "LOTRO po Polsku jest już uruchomione. Jego okno może być zminimalizowane albo otwarte na innym koncie Windows na tym komputerze.";

    public static void Show() => NativeMessageBox.Show(Text, Caption);
}

namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// Shown instead of the app when it was started as administrator (owner decision of 2026-12-13 on #1707).
/// The app does not restart itself without those rights: on a PC that gives them without asking, that could
/// go round for ever.
/// </summary>
internal static class AdminStartMessage
{
    internal const string Caption = "LOTRO po Polsku – uruchom bez uprawnień administratora";

    internal const string Text =
        "LOTRO po Polsku nie potrzebuje już uprawnień administratora. Zamknij to okno i uruchom program zwykłym " +
        "podwójnym kliknięciem.\n\n" +
        "Jeśli ten komunikat wraca, kliknij ikonę programu prawym przyciskiem, wybierz Właściwości → Zgodność " +
        "i odznacz „Uruchom ten program jako administrator”.";

    public static void Show() => NativeMessageBox.Show(Text, Caption);
}

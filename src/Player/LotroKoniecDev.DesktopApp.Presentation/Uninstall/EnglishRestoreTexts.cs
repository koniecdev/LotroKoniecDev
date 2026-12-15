namespace LotroKoniecDev.DesktopApp.Presentation.Uninstall;

/// <summary>The Polish texts of the uninstaller's question (spec 0022). The question itself is the owner's own words.</summary>
internal static class EnglishRestoreTexts
{
    public const string GameRunning =
        "Gra albo jej launcher działa, więc program nie zmienił plików gry. Odinstalowanie trwa dalej.";

    public const string LauncherStillWriting =
        "Launcher gry jeszcze zapisuje plik z tekstami gry, więc program nie zmienił plików gry. Odinstalowanie trwa dalej.";

    public static string Question(string folder) =>
        $"Przywrócić angielską wersję gry?\n\nFolder gry: {folder}\n\n„Tak” usuwa plik z polskimi tekstami gry, a " +
        "launcher gry pobierze czysty, angielski plik przy następnym uruchomieniu. „Nie” zostawia grę po polsku.";

    public static string Failed(string folder) =>
        $"Nie udało się zmienić plików gry w folderze {folder}. Odinstalowanie trwa dalej.";
}

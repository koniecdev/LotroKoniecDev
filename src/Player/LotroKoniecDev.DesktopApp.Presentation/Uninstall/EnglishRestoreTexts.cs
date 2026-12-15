namespace LotroKoniecDev.DesktopApp.Presentation.Uninstall;

/// <summary>
/// The Polish texts of the uninstaller's question (spec 0022). The question itself is the owner's own words. The
/// explanation names no button: Windows draws them in its own language.
/// </summary>
internal static class EnglishRestoreTexts
{
    public const string GameRunning =
        "Gra albo jej launcher działa, więc program nie zmienił plików gry. Odinstalowanie trwa dalej.";

    public const string FileStillInUse =
        "Inny program zapisuje teraz plik z tekstami gry, więc program nie zmienił plików gry. Odinstalowanie trwa dalej.";

    public static string Question(string folder) =>
        $"Przywrócić angielską wersję gry?\n\nFolder gry: {folder}\n\nJeśli tak, program usunie plik z polskimi " +
        "tekstami gry, a launcher gry pobierze czysty, angielski plik przy następnym uruchomieniu. Jeśli nie, gra " +
        "zostanie po polsku.";

    /// <summary>No „Graj” comes after an uninstall, so the player gets the 2 GB back by hand.</summary>
    public static string OldFileKept(string path) =>
        $"Gra ma już angielski plik z tekstami, ale program nie mógł usunąć starego pliku {path}. Możesz go usunąć " +
        "sam. Odinstalowanie trwa dalej.";

    public static string Failed(string folder) =>
        $"Nie udało się dokończyć zmian w plikach gry w folderze {folder}. Odinstalowanie trwa dalej.";
}

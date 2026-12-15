using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The Polish texts around the write rights to a game folder that Windows protects (#1707). They name the
/// text file and not the folder, because every run that asks ends at that file: a patch writes it, and a clean
/// start moves it aside.
/// </summary>
internal static class GameFolderAccessTexts
{
    public const string Waiting = "Czekam na Twój wybór.";

    public const string WholeFolderNote =
        "Wybierasz raz. Launcher gry też przestanie pytać o zgodę administratora przy każdym uruchomieniu. " +
        "W zamian każdy program i każde konto na tym komputerze będą mogły zmieniać wszystkie pliki w tym " +
        "folderze, także launcher i deinstalator gry, tak jak w domyślnym folderze Steam.";

    public const string GameFileOnlyNote =
        $"Każdy program i każde konto na tym komputerze będą mogły zmieniać tylko plik {DatFileConstants.DatFileName}. " +
        "Launcher gry nadal będzie pytał o zgodę administratora przy każdym uruchomieniu. Gdy usuniesz ten plik, " +
        "a launcher pobierze go od nowa, trzeba będzie wybrać jeszcze raz.";

    public const string Declined =
        "Spolszczenie nie zostało nałożone, bo program nie może zmienić pliku z tekstami gry. " +
        "Kliknij „Graj” jeszcze raz i wybierz, co wolno zmieniać.";

    public const string RepairNotPossible =
        "Uruchomiono launcher gry, ale część tekstów będzie po angielsku, bo program nie może zmienić pliku z tekstami gry.";

    public static string Question(string folder) =>
        "Gra jest w folderze chronionym przez Windows, więc program nie może zmienić pliku z tekstami gry " +
        $"i nałożyć spolszczenia. Folder gry: {folder}. Wybierz, co wolno będzie zmieniać. " +
        "Potem Windows zapyta o zgodę administratora.";

    /// <summary>A clean start renames the game file, so it needs the whole folder (spec 0022).</summary>
    public static string CleanStartQuestion(string folder) =>
        "Gra jest w folderze chronionym przez Windows. Żeby launcher gry mógł zrobić czysty plik z tekstami gry, " +
        $"program musi odłożyć obecny plik na bok, a do tego potrzebuje zgody na zmiany w całym folderze gry: {folder}. " +
        "Potem Windows zapyta o zgodę administratora.";

    /// <summary>It never asks the player to turn an antivirus off (owner decision of 2026-12-08 on #1679).</summary>
    public static string GrantFailed(string folder) =>
        $"Program nadal nie może zmienić pliku {folder}\\{DatFileConstants.DatFileName}, więc spolszczenie nie " +
        "zostało nałożone. Sprawdź, czy nie blokuje go program antywirusowy.";

    /// <summary>
    /// No steps for changing the rights by hand: the app refused this folder because opening it could be unsafe.
    /// It also covers a folder of the player's own, where an antivirus can be what refuses the write.
    /// </summary>
    public static string Refused(string folder) =>
        $"Spolszczenie nie zostało nałożone, bo program nie może zmienić pliku z tekstami gry w folderze {folder}. " +
        "Sprawdź, czy nie blokuje go program antywirusowy. Jeśli nie, skopiuj grę do zwykłego folderu, na przykład " +
        "C:\\Games\\LOTRO, i wybierz go w „Ustawieniach”.";
}

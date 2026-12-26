using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The status texts of „Graj” (every text in the app is Polish, owner decision on #42). The patcher's
/// English errors go to the log, never to the player.
/// </summary>
internal static class PatchAndPlayTexts
{
    public const string Ready = "Gotowe.";

    public const string Launching = "Sprawdzam spolszczenie i uruchamiam grę…";

    /// <summary>Also true while the app only waits for the server's answer (owner decision of 2026-12-23 on #1381).</summary>
    public const string WaitingForDownload =
        "Czekam na plik spolszczenia z serwera. Na wolnym łączu może to trochę potrwać.";

    /// <summary>The launch does not wait for the game, so the app never knows when it closes.</summary>
    public const string LauncherStarted = "Uruchomiono launcher gry.";

    public const string PatchedAndLauncherStarted = "Spolszczenie nałożone. Uruchomiono launcher gry.";

    public const string LauncherStartedNothingApplied =
        "Uruchomiono launcher gry, ale z pliku spolszczenia nie nałożono żadnego tekstu.";

    public const string LauncherStartedRepairFailed =
        "Uruchomiono launcher gry, ale część tekstów będzie po angielsku: nie udało się ponownie nałożyć spolszczenia.";

    public const string UsedEarlierDownload = "Nie udało się pobrać nowego spolszczenia, więc użyto pobranego wcześniej.";

    public const string NoDownloadYet =
        "Nie udało się pobrać spolszczenia, a na tym komputerze nie ma jeszcze pobranego pliku. " +
        "Sprawdź połączenie z internetem albo spróbuj ponownie później.";

    /// <summary>The server answered, but its file failed the integrity check, and no earlier download exists.</summary>
    public const string DownloadRefused =
        "Serwer przysłał plik spolszczenia, który nie przeszedł sprawdzenia, a na tym komputerze nie ma jeszcze " +
        "pobranego pliku. Spróbuj ponownie później.";

    /// <summary>The file is over the size limit of this version, and no earlier download exists. The connection is not the cause.</summary>
    public const string DownloadTooLarge =
        "Plik spolszczenia na serwerze jest za duży dla tej wersji programu, a na tym komputerze nie ma jeszcze " +
        "pobranego pliku.";

    public const string GameFileMissing = "Nie znaleziono pliku gry w wybranym folderze. Sprawdź folder gry w „Ustawieniach”.";

    /// <summary>The player can repair it, so it comes with no error report (ADR-0083 §5).</summary>
    public const string GameFileDamaged =
        "Plik z tekstami gry jest uszkodzony. Kliknij „Napraw teksty” w „Ustawieniach”, a potem „Graj”.";

    public const string GameRunning = "Gra albo jej launcher już działa. Zamknij je i spróbuj ponownie.";

    public const string LauncherNotFound =
        "Nie znaleziono pliku LotroLauncher.exe w folderze gry. Sprawdź folder gry w „Ustawieniach”.";

    public const string LauncherStartFailed = "Nie udało się uruchomić launchera gry.";

    public const string PatchFailed = "Nie udało się nałożyć spolszczenia.";

    public const string WorkspaceFailed = "Nie udało się przygotować plików spolszczenia w folderze programu.";

    public const string Failed = "Coś poszło nie tak.";

    public const string CloseRefused = "Poczekaj, aż ta operacja się skończy. Potem zamknij okno.";

    /// <summary>The main window's line while „Spolszczenie” is off (spec 0022).</summary>
    public const string TranslationOff = "Spolszczenie jest wyłączone. Włączysz je w „Ustawieniach”.";

    public const string LauncherStartedTranslationOff = "Spolszczenie jest wyłączone. Uruchomiono launcher gry.";

    public const string TranslationTurnedOff =
        "Spolszczenie wyłączone. Uruchomiono launcher gry: pobierze teraz angielski plik z tekstami gry, " +
        "a potem możesz grać po angielsku.";

    public const string RepairStarted =
        "Uruchomiono launcher gry: pobierze teraz czysty plik z tekstami gry. Gdy pokaże ekran logowania, zamknij go " +
        "i kliknij „Graj”, a program nałoży spolszczenie od nowa.";

    /// <summary>„Graj” settles only while no launcher or game runs, so the program that holds the file is another one.</summary>
    public const string CleanStartNotFinished =
        "Inny program wciąż zapisuje plik z tekstami gry, więc nic w nim nie zmieniono. Uruchomiono launcher gry: " +
        "gdy pokaże ekran logowania, zamknij go i kliknij „Graj”.";

    public const string CleanStartOldFileKept =
        "Launcher gry zrobił nowy plik z tekstami gry, ale program nie mógł usunąć starego. Usunie go przy " +
        "następnym „Graj”. Uruchomiono launcher gry.";

    public const string CleanStartSettleFailed =
        "Nie udało się sprawdzić pliku z tekstami gry, który zrobił launcher gry.";

    /// <summary>Windows shows it on its "this app is preventing shutdown" screen (owner decision of 2026-12-06).</summary>
    public const string SessionEndReason = "Trwa nakładanie spolszczenia";

    /// <summary>Only the view model adds it, together with the report it offers (spec 0020).</summary>
    public const string LogHint = "Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.";

    /// <summary>Owner decision 3 of 2026-11-18: name the file, say how to clear it, never fall back to the download.</summary>
    public static string OverrideMissing(string path) =>
        $"Nie znaleziono pliku {path}, wybranego w „Ustawieniach”. Podłącz dysk z tym plikiem albo wyczyść pole " +
        "„Własny plik polish.txt” w „Ustawieniach”, a program pobierze spolszczenie z serwera.";

    public static string OverrideUnreadable(string path) =>
        $"Nie udało się odczytać pliku {path}, wybranego w „Ustawieniach”. Zamknij program, który może go blokować, " +
        "i spróbuj ponownie.";

    /// <summary>
    /// The server confirmed a download that is no longer on disk, so it sends nothing new; #1380 removes
    /// the need for this step.
    /// </summary>
    public static string DownloadMissing(string path) =>
        $"Brakuje pobranego pliku spolszczenia {path}. Usuń też plik {path}.etag i spróbuj ponownie, " +
        "a program pobierze spolszczenie od nowa.";

    /// <summary>The owner decision of 2026-12-14: the old file goes back, and the next „Graj” tries again.</summary>
    public static string CleanStartFailed(bool willRetry) =>
        "Launcher gry nie zrobił całego nowego pliku z tekstami gry, więc program przywrócił poprzedni plik i gra nadal ma " +
        "polskie teksty." + (willRetry ? " Program spróbuje ponownie przy następnym „Graj”." : string.Empty);

    /// <summary>Owner decision 1 of 2026-12-15: a clean start needs the whole folder.</summary>
    public static string CleanStartNeedsWholeFolder(bool translationEnabled) =>
        CleanStartNotDone(translationEnabled) +
        "program nie może zmieniać plików w folderze gry. Kliknij „Graj” jeszcze raz i wybierz „Cały folder gry”.";

    public static string CleanStartFolderRefused(string folder, bool translationEnabled) =>
        CleanStartNotDone(translationEnabled) +
        $"program nie może zmieniać plików w folderze {folder}. Skopiuj grę do zwykłego folderu, na przykład " +
        "C:\\Games\\LOTRO, i wybierz go w „Ustawieniach”.";

    public static string SetAsideFailed(bool translationEnabled) =>
        CleanStartNotDone(translationEnabled) + "nie udało się odłożyć pliku z tekstami gry na bok.";

    /// <returns>The text, and whether the player can report the error: not when they can fix its cause.</returns>
    public static (string Text, bool IsReportable) ForError(Error error) => error.Code switch
    {
        DomainErrors.GameLaunch.AlreadyRunningCode => (GameRunning, false),
        DomainErrors.GameLaunch.LauncherNotFoundCode => (LauncherNotFound, false),
        DomainErrors.GameLaunch.LaunchFailedCode => (LauncherStartFailed, true),
        DomainErrors.GameLaunch.RepatchFailedCode => (PatchFailed, true),
        DomainErrors.DesktopPatchWorkspace.FileSystemErrorCode => (WorkspaceFailed, true),
        DomainErrors.DesktopPatchWorkspace.SourceUnreadableCode => (WorkspaceFailed, true),
        DomainErrors.GameUpdateCheck.VersionFileErrorCode => (WorkspaceFailed, true),
        DomainErrors.TranslationFileSync.CacheWriteErrorCode => (WorkspaceFailed, true),
        _ => (Failed, true)
    };

    public static string WithEarlierDownloadNote(string text, bool usedEarlierDownload) =>
        usedEarlierDownload ? $"{text} {UsedEarlierDownload}" : text;

    private static string CleanStartNotDone(bool translationEnabled) =>
        translationEnabled
            ? "Stare polskie teksty zostały w grze, bo "
            : "Gra nadal ma polskie teksty, bo ";
}

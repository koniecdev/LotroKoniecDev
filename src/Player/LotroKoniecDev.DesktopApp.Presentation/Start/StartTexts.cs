using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;

namespace LotroKoniecDev.DesktopApp.Presentation.Start;

/// <summary>
/// The start window's Polish texts, and the line it hands to the main window (every text in the app is
/// Polish, #42 and #43). No text tells the player to download an installer by hand (ADR-0080 §7), or to
/// turn an antivirus off: it asks them to check that it does not block the app (#1679).
/// </summary>
internal static class StartTexts
{
    public const string Checking = "Sprawdzam, czy jest nowa wersja…";

    public const string StartingInstaller = "Uruchamiam instalator…";

    private const string AntivirusHint =
        "Częstą przyczyną jest program antywirusowy: sprawdź, czy nie blokuje „LOTRO po Polsku”.";

    public static string Downloading(DesktopVersion version) => $"Pobieram wersję {version}…";

    public static string WaitingForInstaller(DesktopVersion version) =>
        $"Instaluję wersję {version}. Program sam uruchomi się ponownie.";

    public static string CheckFailed(Error error, string installedVersion) =>
        $"Nie udało się sprawdzić aktualizacji: {Reason(error)}. Program działa dalej w wersji {installedVersion}.";

    public static string InstallFailed(Error error, string installedVersion) =>
        error.Code == DomainErrors.AppUpdate.InstallerFailedCode
            ? $"Aktualizacja się nie udała: {Reason(error)}. {AntivirusHint} Program działa dalej w wersji {installedVersion} i spróbuje ponownie przy następnym uruchomieniu."
            : $"Aktualizacja się nie udała: {Reason(error)}. Program działa dalej w wersji {installedVersion}.";

    public static string Skipped(AppUpdateRecordKind failedAttempt, string installedVersion) =>
        failedAttempt == AppUpdateRecordKind.DownloadFailed
            ? $"Tym razem program nie szukał aktualizacji, bo ostatnie pobieranie się nie udało. Działa w wersji {installedVersion} i spróbuje ponownie przy następnym uruchomieniu."
            : $"Aktualizacja się nie udała. {AntivirusHint} Program działa w wersji {installedVersion} i spróbuje ponownie przy następnym uruchomieniu.";

    private static string Reason(Error error) => error.Code switch
    {
        DomainErrors.AppUpdate.NetworkErrorCode => "brak połączenia z GitHubem",
        DomainErrors.AppUpdate.TimedOutCode => "GitHub nie odpowiedział na czas",
        DomainErrors.AppUpdate.RateLimitedCode => "GitHub chwilowo ogranicza liczbę zapytań, spróbuj później",
        DomainErrors.AppUpdate.UnexpectedStatusCode => "GitHub odpowiedział błędem",
        DomainErrors.AppUpdate.HostRefusedCode => "odpowiedź przyszła spoza GitHuba",
        DomainErrors.AppUpdate.ResponseTooLargeCode => "odpowiedź GitHuba jest za duża",
        DomainErrors.AppUpdate.InvalidResponseCode => "GitHub odpowiedział w nieznanym formacie",
        DomainErrors.AppUpdate.NoDesktopReleaseCode => "na GitHubie nie ma jeszcze wydania aplikacji",
        DomainErrors.AppUpdate.ChecksumFileInvalidCode => "plik z sumą kontrolną jest nieprawidłowy",
        DomainErrors.AppUpdate.HashMismatchCode => "pobrany instalator nie zgadza się z sumą kontrolną",
        DomainErrors.AppUpdate.SignatureInvalidCode => "brak ważnego podpisu autora programu",
        DomainErrors.AppUpdate.FileSystemErrorCode => "błąd zapisu lub odczytu pliku na dysku (szczegóły w logu programu)",
        DomainErrors.AppUpdate.InstallerStartCancelledCode => "nie zgodzono się na uruchomienie instalatora",
        DomainErrors.AppUpdate.InstallerStartFailedCode => "nie udało się uruchomić instalatora",
        DomainErrors.AppUpdate.InstallerFailedCode => "instalator zakończył pracę z błędem (szczegóły w pliku update-install.log w folderze updates programu)",
        _ => "nieoczekiwany błąd"
    };
}

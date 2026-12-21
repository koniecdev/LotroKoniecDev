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

    public const string WaitingForCrashAnswer = "Czekam na Twoją odpowiedź w oknie raportu…";

    public const string SendingCrashReport = "Wysyłam raport o ostatnim błędzie…";

    private const string AntivirusHint =
        "Częstą przyczyną jest program antywirusowy: sprawdź, czy nie blokuje „LOTRO po Polsku”.";

    public static string Downloading(DesktopVersion version) => $"Pobieram wersję {version}…";

    public static string WaitingForInstaller(DesktopVersion version) =>
        $"Instaluję wersję {version}. Program sam uruchomi się ponownie.";

    public static string CheckFailed(Error error, string installedVersion) =>
        $"Nie udało się sprawdzić aktualizacji: {Reason(error).Text}. Program działa dalej w wersji {installedVersion}.";

    public static string InstallFailed(Error error, string installedVersion) =>
        error.Code == DomainErrors.AppUpdate.InstallerFailedCode
            ? $"Aktualizacja się nie udała: {Reason(error).Text}. {AntivirusHint} Program działa dalej w wersji {installedVersion} i spróbuje ponownie przy następnym uruchomieniu."
            : $"Aktualizacja się nie udała: {Reason(error).Text}. Program działa dalej w wersji {installedVersion}.";

    public static string Skipped(AppUpdateRecordKind failedAttempt, string installedVersion) =>
        failedAttempt == AppUpdateRecordKind.DownloadFailed
            ? $"Tym razem program nie szukał aktualizacji, bo ostatnie pobieranie się nie udało. Działa w wersji {installedVersion} i spróbuje ponownie przy następnym uruchomieniu."
            : $"Aktualizacja się nie udała. {AntivirusHint} Program działa w wersji {installedVersion} i spróbuje ponownie przy następnym uruchomieniu.";

    /// <summary>The install on record holds another program, so the shortcuts the installer made start that one (#1712).</summary>
    public static string NotTheInstalledCopy(string installedVersion) =>
        $"Ta kopia programu nie aktualizuje się sama, bo nie działa z folderu instalacji. Zainstalowany program aktualizuje się sam: uruchom go ze skrótu „LOTRO po Polsku” w menu Start lub na pulpicie. Ta kopia działa w wersji {installedVersion}.";

    /// <summary>
    /// Whether the player can report the error with the app's log (spec 0020). A network that fails and a release
    /// the app refuses are not errors of this app. A failed installer has its cause in a log of its own, so the start
    /// window offers its report with that log instead (#1723).
    /// </summary>
    public static bool IsReportable(Error error) => Reason(error).IsReportable;

    private static (string Text, bool IsReportable) Reason(Error error) => error.Code switch
    {
        DomainErrors.AppUpdate.NetworkErrorCode => ("brak połączenia z GitHubem", false),
        DomainErrors.AppUpdate.TimedOutCode => ("GitHub nie odpowiedział na czas", false),
        DomainErrors.AppUpdate.RateLimitedCode => ("GitHub chwilowo ogranicza liczbę zapytań, spróbuj później", false),
        DomainErrors.AppUpdate.UnexpectedStatusCode => ("GitHub odpowiedział błędem", false),
        DomainErrors.AppUpdate.HostRefusedCode => ("odpowiedź przyszła spoza GitHuba", false),
        DomainErrors.AppUpdate.ResponseTooLargeCode => ("odpowiedź GitHuba jest za duża", false),
        DomainErrors.AppUpdate.InvalidResponseCode => ("GitHub odpowiedział w nieznanym formacie", false),
        DomainErrors.AppUpdate.NoDesktopReleaseCode => ("na GitHubie nie ma jeszcze wydania aplikacji", false),
        DomainErrors.AppUpdate.ChecksumFileInvalidCode => ("plik z sumą kontrolną jest nieprawidłowy", false),
        DomainErrors.AppUpdate.HashMismatchCode => ("pobrany instalator nie zgadza się z sumą kontrolną", false),
        DomainErrors.AppUpdate.SignatureInvalidCode => ("brak ważnego podpisu autora programu", false),
        DomainErrors.AppUpdate.FileSystemErrorCode => ("błąd zapisu lub odczytu pliku na dysku (szczegóły w logu programu)", true),
        DomainErrors.AppUpdate.InstallerStartFailedCode => ("nie udało się uruchomić instalatora", false),
        DomainErrors.AppUpdate.InstallerFailedCode => ("instalator zakończył pracę z błędem (szczegóły w pliku update-install.log w folderze updates programu)", false),
        _ => ("nieoczekiwany błąd", true)
    };
}

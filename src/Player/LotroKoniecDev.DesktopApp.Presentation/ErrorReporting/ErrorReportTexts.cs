using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>The Polish texts of the error report (spec 0020, "Polish texts"). None of them promises that a report holds no name.</summary>
internal static class ErrorReportTexts
{
    public const string Note =
        "Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu, wersję programu i systemu Windows " +
        "oraz ostatnie 200 wierszy logu.";

    public const string NoteWithoutLog =
        "Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu oraz wersję programu i systemu Windows.";

    /// <summary>The wording the owner approved on #1723.</summary>
    public const string InstallerNote =
        "Raport trafi do Sentry, usługi, w której zbieramy błędy. Zawiera opis błędu, wersję programu i systemu Windows " +
        "oraz log instalatora z ostatniej próby aktualizacji.";

    public const string AppLogLabel = "Ostatnie wiersze logu";

    public const string InstallerLogLabel = "Log instalatora";

    public const string AppLogMissing = "Nie udało się odczytać logu, więc raport go nie zawiera.";

    public const string InstallerLogMissing = "Nie udało się odczytać logu instalatora, więc raport go nie zawiera.";

    public const string CrashQuestion = "Ostatnio aplikacja zamknęła się z błędem. Wysłać raport?";

    public const string Send = "Wyślij raport";

    public const string SendAgain = "Wyślij ponownie";

    public const string Decline = "Nie wysyłaj";

    public const string Close = "Zamknij";

    public const string Sending = "Wysyłam raport…";

    public const string Copied = "Raport skopiowany.";

    public const string CopyFailed = "Nie udało się skopiować raportu.";

    /// <summary>For a newer report that took the place of a failed one: the control can no longer send or copy that one.</summary>
    public const string EarlierNotSent = "Poprzedniego raportu nie udało się wysłać.";

    private const string TryAnotherWay = "Możesz też skopiować raport i wysłać go nam na Discordzie.";

    public static string Sent(string reportNumber) =>
        $"Raport wysłany. Numer raportu: {reportNumber}. Podaj ten numer na Discordzie, jeśli chcesz coś dopisać albo poprosić o usunięcie raportu.";

    public static string NotSent(Error error) => error.Code switch
    {
        DomainErrors.ErrorReport.NetworkErrorCode =>
            $"Nie udało się wysłać raportu. Sprawdź połączenie z internetem i spróbuj ponownie. {TryAnotherWay}",
        DomainErrors.ErrorReport.LimitReachedCode =>
            $"Sentry nie przyjmuje teraz więcej raportów. Spróbuj ponownie później. {TryAnotherWay}",
        _ => $"Nie udało się wysłać raportu. Spróbuj ponownie później. {TryAnotherWay}"
    };

    /// <summary>The player can still reach the page or the folder by hand.</summary>
    public static string NotOpened(string target) => $"Nie udało się otworzyć: {target}";
}

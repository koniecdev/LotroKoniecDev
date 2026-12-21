namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

/// <summary>The Polish texts of the two consents (spec 0021, "Polish texts").</summary>
internal static class ConsentTexts
{
    /// <summary>
    /// Goes up only when what a box covers changes. The old consents then end, and the app asks again (spec 0021).
    /// </summary>
    public const int Version = 1;

    public const string Intro =
        "Czy LOTRO po Polsku może wysyłać nam dane bez Twojego kliknięcia? Obie zgody są dobrowolne, a program działa tak samo bez nich.";

    public const string CrashReportsLabel = "Wysyłaj raporty o błędach automatycznie";

    public const string CrashReportsNote =
        "Gdy program zamknie się z błędem, przy następnym uruchomieniu sam wyśle raport o tym błędzie, bez pytania. " +
        "Raport zawiera to samo, co raport wysyłany przyciskiem: opis błędu, wersję programu, systemu Windows i .NET " +
        "oraz ostatnie 200 wierszy logu. Mogą w nim zostać nazwy, których program nie rozpozna. " +
        "Inne błędy nadal wysyłasz przyciskiem „Wyślij raport”.";

    public const string UsageStatisticsLabel = "Wysyłaj statystyki użycia";

    public const string UsageStatisticsNote =
        "Przy każdym uruchomieniu program wysyła wersję programu i czas startu, a przy następnym także to, czy " +
        "poprzednie uruchomienie zakończyło się błędem i kiedy się zakończyło. Dołącza do tego losowy numer instalacji " +
        "i losowy numer uruchomienia. Dzięki temu wiemy, ilu graczy ma daną wersję i jak często program się wywraca. " +
        "Numer instalacji jest nowy przy każdej wersji programu, a żaden z tych numerów nie powstaje z danych o Tobie " +
        "ani o komputerze.";

    public const string CommonNote =
        "Dane trafiają do Sentry, usługi, w której zbieramy błędy, na serwery w UE. Sentry otrzymuje też Twój adres IP. " +
        "Każdą zgodę możesz w każdej chwili zmienić w ustawieniach programu. Cofnięcie zgody nie usuwa tego, co już wysłano.";

    public const string SettingsNote = "Zmiana działa od razu i zostaje zapisana. „Anuluj” jej nie cofa.";

    /// <summary>The write failed and the file was deleted instead, so the next start asks again (#1737).</summary>
    public const string SaveFailedAsksAgain =
        "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program " +
        "zapyta o zgody od nowa.";

    /// <summary>The settings: the write and the delete both failed, so the answer on disk comes back.</summary>
    public const string SaveFailedOldChoiceReturns =
        "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu wróci " +
        "poprzedni wybór.";

    /// <summary>
    /// The question: the write and the delete both failed. The "asked, both off" written before the window showed
    /// stays on disk, so the player never made the choice that comes back (owner decision on #1737).
    /// </summary>
    public const string QuestionSaveFailedBothOff =
        "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu obie " +
        "zgody będą wyłączone. Możesz je włączyć w ustawieniach programu.";

    public const string LastRunCrashed = "Ostatnio aplikacja zamknęła się z błędem.";
}

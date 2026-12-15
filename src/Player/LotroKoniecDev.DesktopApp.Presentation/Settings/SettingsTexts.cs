using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.DesktopApp.Presentation.Settings;

/// <summary>The Polish texts about the settings file and the settings window (owner decision 1 on #43).</summary>
internal static class SettingsTexts
{
    public const string FileUnreadable =
        "Nie udało się odczytać pliku ustawień, więc program używa ustawień domyślnych. " +
        "Przy pierwszym zapisie odłoży ten plik obok, pod nazwą zaczynającą się od config.json.broken.";

    public const string FileBroken =
        "Plik ustawień jest uszkodzony, więc program używa ustawień domyślnych. " +
        "Przy pierwszym zapisie odłoży ten plik obok, pod nazwą zaczynającą się od config.json.broken.";

    public const string FileSetAside =
        "Nie dało się użyć pliku ustawień, więc program zaczął od ustawień domyślnych. " +
        "Stary plik leży obok config.json, pod nazwą zaczynającą się od config.json.broken.";

    public const string GameFolderDropped =
        "Folder gry w pliku ustawień nie jest pełną ścieżką, więc program go pominął.";

    public const string TranslationFileDropped =
        "Ścieżka do własnego pliku tłumaczenia w pliku ustawień nie jest pełną ścieżką, więc program ją pominął.";

    public const string TranslationEnabledDropped =
        "Ustawienie „Spolszczenie” w pliku ustawień ma złą wartość, więc program je pominął i spolszczenie jest włączone.";

    public const string TranslationSwitchNote =
        "Gdy wyłączysz spolszczenie, przy następnym „Graj” launcher gry pobierze czysty, angielski plik z tekstami gry.";

    public const string RepairNote =
        "Gdy w grze zostały stare polskie teksty, na przykład po programie w wierszu poleceń. Przy następnym „Graj” " +
        "launcher gry pobierze czysty plik z tekstami gry, a przy kolejnym program nałoży na niego spolszczenie od nowa.";

    public const string RepairRequested = "Teksty zostaną naprawione przy następnym „Graj” z włączonym spolszczeniem.";

    public const string RepairFailed = "Nie udało się zapisać prośby o naprawę tekstów.";

    public const string RepairWhileSetAside =
        "Plik z tekstami gry jest teraz odłożony, więc naprawy nie da się zamówić. Najpierw kliknij „Graj”.";

    public const string RepairWithdrawn = "Anulowano naprawę tekstów.";

    public const string RepairWithdrawFailed = "Nie udało się anulować naprawy tekstów.";

    public const string RepairWithdrawTooLate =
        "Plik z tekstami gry jest już odłożony, więc naprawy nie da się anulować. Dokończy ją następne „Graj”.";

    public const string RepairBusy = "Trwa inna operacja. Spróbuj, gdy się skończy.";

    public const string NoGameFolder =
        $"Wskaż folder gry, czyli folder z plikiem {DatFileConstants.DatFileName}.";

    public const string TranslationFileMissingOnSave = "Nie ma takiego pliku tłumaczenia. Wskaż istniejący plik albo zostaw pole puste.";

    public const string SaveFailed =
        "Nie udało się zapisać pliku ustawień. Zmiany działają do zamknięcia programu.";

    public const string PickerFailed = "Nie udało się otworzyć okna wyboru.";

    public const string Busy = "Trwa inna operacja. Zapisz, gdy się skończy.";

    public static string TranslationFileMissing(string path) =>
        $"Nie ma pliku tłumaczenia {path}. Program zostawia go w ustawieniach: podłącz dysk z tym plikiem albo zmień go w ustawieniach.";

    public static string NoGameIn(string folder) =>
        $"W folderze {folder} nie ma pliku {DatFileConstants.DatFileName}. Wskaż folder gry LOTRO.";
}

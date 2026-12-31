using System.Globalization;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.Frontend.Components.Pages.ImportExport;

/// <summary>
/// The Polish text of each notice of a catalog import. The API sends a code with its data and an English sentence
/// (ADR-0044 §1).
/// </summary>
internal static class CatalogImportWarningDisplay
{
    /// <summary><see langword="null"/> for a code that is not here.</summary>
    public static string? FindText(CatalogImportWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        string? text = warning.Code switch
        {
            CatalogImportWarningCodes.RecordWithoutTexts => $"pominięto wpisy bez tekstów. {HowOften(warning)}",
            CatalogImportWarningCodes.RecordWithoutName => $"pominięto wpisy bez nazwy. {HowOften(warning)}",
            CatalogImportWarningCodes.CategoryWithoutName =>
                $"wpisy mają numer zamiast kategorii, bo lista kategorii nie ma dla niego nazwy. {HowOften(warning)}",
            CatalogImportWarningCodes.TextInUnknownPlace =>
                $"nie odczytano tekstów z miejsca „{string.Join(", ", warning.Details)}”, bo import go nie zna. {HowOften(warning)}",
            CatalogImportWarningCodes.CategoryWithoutGroup =>
                $"te nazwy nie mają swojej grupy, więc stoją w „Pozostałe”: {string.Join(", ", warning.Details)}.",
            CatalogImportWarningCodes.NewZone => $"nowe krainy w katalogu: {string.Join(", ", warning.Details)}.",
            _ => null
        };

        return text is null ? null : $"{warning.File}: {text}";
    }

    public static string UnknownText(CatalogImportWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        return $"{warning.File}: serwer przysłał uwagę, której ta strona nie zna.";
    }

    private static string HowOften(CatalogImportWarning warning) =>
        string.Create(CultureInfo.InvariantCulture, $"Liczba: {warning.Count}, pierwsze ID: {warning.FirstDid}.");
}

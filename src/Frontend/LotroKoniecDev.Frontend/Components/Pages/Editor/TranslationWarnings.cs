using LotroKoniecDev.TranslationSystem.Contracts.Translations;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// Everything that stops a save once (#1571): the slips of the text and the glossary terms it misses. The
/// editor and the list use this one check, so they never disagree about a text.
/// </summary>
internal static class TranslationWarnings
{
    public static IReadOnlyList<TranslationSlip> For(TranslationDetailResponse row, string? translatedText)
    {
        ArgumentNullException.ThrowIfNull(row);

        return translatedText is null
            ? []
            :
            [
                .. TranslationSlipChecker.Check(row.SourceText, translatedText),
                .. GlossaryTermChecker.Check(row.GlossaryTerms, StoredPolish.From(translatedText, row.SourceText))
            ];
    }
}

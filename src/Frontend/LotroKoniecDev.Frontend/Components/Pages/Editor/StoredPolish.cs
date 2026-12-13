using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// A typed Polish text as the save stores it: without the characters no text of the game uses (ADR-0043)
/// and without the Enter at its end (#1476). The slip checks and the "unchanged" checks read this form.
/// </summary>
internal static class StoredPolish
{
    public static string From(string typedText, string sourceText) =>
        TrailingLineBreaks.RemoveFrom(UnsupportedCharacters.RemoveFrom(typedText), sourceText);
}

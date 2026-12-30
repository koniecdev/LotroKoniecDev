using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.Frontend.Components.Pages.Editor;

/// <summary>
/// Where the editor was opened from: the translation list (#1452) or a catalog entry (#371). Each knows its own
/// state in the editor's address, so every way out of the editor asks this and keeps the translator's place.
/// </summary>
internal interface IEditorOrigin
{
    /// <summary>The editor of another text, which comes back to the same origin.</summary>
    /// <param name="place">
    /// The row's place in the translation list (#1490). An entry ignores it, because the entry itself has the order
    /// of its texts.
    /// </param>
    string ToEditorRelativeUri(TranslationId id, string? place = null);

    string ToBackRelativeUri();

    /// <summary>
    /// Where "Zapisz i następny" or "Następny" ends when no text follows. The note there says whether that press
    /// saved.
    /// </summary>
    string ToBackRelativeUriAfterTheLast(bool saved);
}

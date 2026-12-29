namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// How much of an entry is approved (spec 0008). An entry with no text to translate is in none of the three,
/// so only a list with no filter shows it.
/// </summary>
public enum CatalogEntryProgressFilter
{
    /// <summary>No approved text. Drafts may wait.</summary>
    Untouched,

    /// <summary>At least one approved text, but not all.</summary>
    InProgress,

    /// <summary>Every text is approved.</summary>
    Complete
}

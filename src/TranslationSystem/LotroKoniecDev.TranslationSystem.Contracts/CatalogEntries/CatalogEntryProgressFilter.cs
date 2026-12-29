namespace LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

/// <summary>
/// How much of an entry is approved (spec 0008). An entry with no text to translate is in none of the three,
/// so only a list with no filter shows it. The numbers are powers of two, because binding joins the names of
/// a comma list and of a repeated option with OR: two filters must not turn into a third one.
/// </summary>
public enum CatalogEntryProgressFilter
{
    /// <summary>No approved text. Drafts may wait.</summary>
    Untouched = 1,

    /// <summary>At least one approved text, but not all.</summary>
    InProgress = 2,

    /// <summary>Every text is approved.</summary>
    Complete = 4
}

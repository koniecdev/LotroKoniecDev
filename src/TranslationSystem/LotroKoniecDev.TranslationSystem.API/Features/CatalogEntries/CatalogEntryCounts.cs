using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The held progress of one entry (#1968). The default value, zero of zero, also stands for an entry that nobody
/// counted yet: no progress filter keeps it, like an entry with no text to translate.
/// </summary>
internal readonly record struct CatalogEntryCounts(int Approved, int TotalSlots)
{
    /// <summary>From 0 to 1.</summary>
    public double ApprovedShare => TotalSlots == 0 ? 0 : (double)Approved / TotalSlots;

    public bool Matches(CatalogEntryProgressFilter? progress) =>
        progress switch
        {
            CatalogEntryProgressFilter.Untouched => TotalSlots > 0 && Approved == 0,
            CatalogEntryProgressFilter.InProgress => Approved > 0 && Approved < TotalSlots,
            CatalogEntryProgressFilter.Complete => TotalSlots > 0 && Approved == TotalSlots,
            _ => true
        };
}

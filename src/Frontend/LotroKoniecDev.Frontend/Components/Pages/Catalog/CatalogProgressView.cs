using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// Kept out of the razor file so the percentage maths can be unit-tested without rendering.
/// </summary>
internal sealed record CatalogProgressView
{
    /// <summary>False for an entry whose texts all have nothing to translate, or that has no text we know.</summary>
    public bool HasTextsToTranslate { get; }

    /// <summary>
    /// <c>100</c> only when every text is approved, and at least <c>1</c> when one is, so a long quest never looks
    /// done or untouched when it is not.
    /// </summary>
    public int ApprovedPercent { get; }

    public static CatalogProgressView From(CatalogEntryProgressResponse progress)
    {
        ArgumentNullException.ThrowIfNull(progress);

        return new CatalogProgressView(progress.TotalSlots > 0, Percent(progress.Approved, progress.TotalSlots));
    }

    private CatalogProgressView(bool hasTextsToTranslate, int approvedPercent)
    {
        HasTextsToTranslate = hasTextsToTranslate;
        ApprovedPercent = approvedPercent;
    }

    private static int Percent(int approved, int total)
    {
        if (total <= 0 || approved <= 0)
        {
            return 0;
        }

        if (approved >= total)
        {
            return 100;
        }

        int rounded = (int)Math.Round(approved / (double)total * 100, MidpointRounding.AwayFromZero);
        return Math.Clamp(rounded, 1, 99);
    }
}

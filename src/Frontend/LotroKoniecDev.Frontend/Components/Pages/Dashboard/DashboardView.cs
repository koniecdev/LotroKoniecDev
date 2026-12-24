using LotroKoniecDev.TranslationSystem.Contracts.Translations;

namespace LotroKoniecDev.Frontend.Components.Pages.Dashboard;

/// <summary>
/// Kept out of the razor file so the percentage maths can be unit-tested without rendering.
/// </summary>
internal sealed record DashboardView
{
    private DashboardView(
        int total,
        int translated,
        int approved,
        int remaining,
        int nothingToTranslate,
        int approvedPercent)
    {
        Total = total;
        Translated = translated;
        Approved = approved;
        Remaining = remaining;
        NothingToTranslate = nothingToTranslate;
        ApprovedPercent = approvedPercent;
    }

    public int Total { get; }

    public int Translated { get; }

    public int Approved { get; }

    public int Remaining { get; }

    /// <summary>The rows every other number leaves out (#1421).</summary>
    public int NothingToTranslate { get; }

    /// <summary><c>0</c> when the catalog is empty.</summary>
    public int ApprovedPercent { get; }

    public static DashboardView From(TranslationStatsResponse stats)
    {
        ArgumentNullException.ThrowIfNull(stats);

        return new DashboardView(
            stats.Total,
            stats.Translated,
            stats.Approved,
            stats.Remaining,
            stats.NothingToTranslate,
            Percent(stats.Approved, stats.Total));
    }

    private static int Percent(int part, int whole)
    {
        if (whole <= 0)
        {
            return 0;
        }

        return (int)Math.Round(part / (double)whole * 100, MidpointRounding.AwayFromZero);
    }
}

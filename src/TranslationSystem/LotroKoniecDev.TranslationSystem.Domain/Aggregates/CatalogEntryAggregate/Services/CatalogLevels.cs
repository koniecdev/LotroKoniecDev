using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

/// <summary>
/// The levels of a zone or a category, without the few entries far from the rest (spec 0008): with them Trollshaws
/// would be 35 to 65 and not 35 to 39.
/// </summary>
/// <param name="Lowest">The 10th percentile.</param>
/// <param name="Highest">The 90th percentile.</param>
public sealed record CatalogLevels(int Lowest, int Median, int Highest)
{
    private const int LowestTenths = 1;
    private const int MedianTenths = 5;
    private const int HighestTenths = 9;

    public CatalogLevelRange Range => Median switch
    {
        <= 50 => CatalogLevelRange.UpTo50,
        <= 65 => CatalogLevelRange.UpTo65,
        <= 95 => CatalogLevelRange.UpTo95,
        <= 105 => CatalogLevelRange.UpTo105,
        <= 129 => CatalogLevelRange.UpTo129,
        <= 139 => CatalogLevelRange.UpTo139,
        _ => CatalogLevelRange.From140
    };

    /// <summary>
    /// Null when no entry has a fixed level. A level below 1 is a code of the game, such as "the level of the
    /// character", and not a level.
    /// </summary>
    public static CatalogLevels? Of(IEnumerable<(int Level, int Entries)> entriesByLevel)
    {
        ArgumentNullException.ThrowIfNull(entriesByLevel);

        (int Level, int Entries)[] sorted =
        [
            .. entriesByLevel.Where(count => count is { Level: >= 1, Entries: > 0 }).OrderBy(count => count.Level)
        ];

        return sorted.Length is 0
            ? null
            : new CatalogLevels(
                PercentileOf(sorted, LowestTenths),
                PercentileOf(sorted, MedianTenths),
                PercentileOf(sorted, HighestTenths));
    }

    /// <summary>The first level that this share of the entries reaches, as <c>percentile_disc</c> in PostgreSQL.</summary>
    private static int PercentileOf((int Level, int Entries)[] sorted, int tenths)
    {
        int total = sorted.Sum(count => count.Entries);
        int reached = 0;

        return sorted
            .First(count =>
            {
                reached += count.Entries;
                return reached * 10 >= total * tenths;
            })
            .Level;
    }
}

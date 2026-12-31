using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// Builds the groups, the zones and their parts for the start page (spec 0008). Every order ends with the name,
/// compared letter by letter, so the page looks the same after each import.
/// </summary>
internal static class CatalogCategoryTree
{
    /// <param name="progress">The held counts. A category that nobody counted yet has none (ADR-0021).</param>
    public static IReadOnlyList<CatalogCategoryGroupResponse> Of(
        IReadOnlyCollection<CatalogCategoryCount> counts,
        IReadOnlyDictionary<(string Kind, string Category), CatalogEntryCounts> progress)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(progress);

        IReadOnlyDictionary<string, CatalogCategoryPlace> places =
            CatalogCategoryPlaces.Of([.. counts.Select(count => count.Category).Distinct()]);

        return
        [
            .. counts
                .GroupBy(
                    count => (count.Kind, count.Category),
                    (key, levels) => new Category(
                        key.Kind,
                        key.Category,
                        places[key.Category],
                        [.. levels],
                        progress.GetValueOrDefault(key)))
                .OrderBy(category => category.IsQuest ? 0 : 1)
                .ThenBy(category => category.Name, StringComparer.Ordinal)
                .GroupBy(category => category.Place.Group)
                .OrderBy(group => group.Key)
                .Select(group => new CatalogCategoryGroupResponse(
                    group.Key,
                    group.Key is CatalogCategoryGroup.Zones ? ZonesOf(group) : NamesOfAGroup(group.Key, group)))
        ];
    }

    private static List<CatalogCategoryRowResponse> NamesOfAGroup(
        CatalogCategoryGroup group,
        IEnumerable<Category> categories)
    {
        IEnumerable<CatalogCategoryRowResponse> byName = NamesOf(categories, category => category.Name)
            .Select(row => row.Response)
            .OrderBy(row => row.Name, StringComparer.Ordinal);

        return group is CatalogCategoryGroup.Story
            ? [.. byName.OrderBy(row => CatalogStoryPlace.Of(row.Name))]
            : [.. byName];
    }

    private static List<CatalogCategoryRowResponse> ZonesOf(IEnumerable<Category> categories) =>
    [
        .. categories
            .GroupBy(category => category.Place.Zone!, ZoneOf)
            .OrderBy(zone => zone.Levels is null)
            .ThenBy(zone => zone.Levels?.Range)
            .ThenBy(zone => zone.HasOnlyDeeds)
            .ThenBy(zone => zone.Levels?.Median)
            .ThenBy(zone => zone.Response.Name, StringComparer.Ordinal)
            .Select(zone => zone.Response)
    ];

    private static Row ZoneOf(string zone, IEnumerable<Category> categoriesOfTheZone)
    {
        Category[] categories = [.. categoriesOfTheZone];
        CatalogLevels? levels = LevelsOf(categories);

        Row[] parts =
        [
            .. NamesOf(categories, category => category.Place.Part!)
                .OrderBy(part => part.HasOnlyDeeds)
                .ThenBy(part => part.Levels is null)
                .ThenBy(part => part.Levels?.Median)
                .ThenBy(part => part.Response.Name, StringComparer.Ordinal)
        ];
        bool hasOnlyItsOwnName = parts is [{ } only] && IsSameName(only.Response.Name, zone);

        return new Row(
            new CatalogCategoryRowResponse(
                zone,
                levels?.Range,
                levels?.Lowest,
                levels?.Highest,
                [
                    .. categories.GroupBy(
                        category => category.Kind,
                        (kind, ofTheKind) => NumbersOf(kind, category: null, [.. ofTheKind]))
                ],
                hasOnlyItsOwnName ? [] : [.. parts.Select(part => part.Response)]),
            levels,
            HasOnlyDeeds(categories));
    }

    /// <summary>
    /// One row per name. The quests come first, so a name that the deeds spell another way has the quests' spelling.
    /// A bare number is one row per kind.
    /// </summary>
    private static IEnumerable<Row> NamesOf(IEnumerable<Category> categories, Func<Category, string> nameOf) =>
        categories.GroupBy(
            category => (
                CatalogCategoryPlaces.Fold(nameOf(category)),
                CatalogCategoryPlaces.IsNumber(category.Name) ? category.Kind : null),
            (_, sameName) =>
            {
                Category[] ofTheName = [.. sameName];
                CatalogLevels? levels = LevelsOf(ofTheName);

                return new Row(
                    new CatalogCategoryRowResponse(
                        nameOf(ofTheName[0]),
                        LevelRange: null,
                        levels?.Lowest,
                        levels?.Highest,
                        [.. ofTheName.Select(category => NumbersOf(category.Kind, category.Name, [category]))],
                        Parts: []),
                    levels,
                    HasOnlyDeeds(ofTheName));
            });

    private static CatalogCategoryNumbersResponse NumbersOf(string kind, string? category, Category[] categories) =>
        new(kind,
            category,
            categories.Sum(counted => counted.Levels.Sum(count => count.Entries)),
            categories.Sum(counted => counted.Progress.Approved),
            categories.Sum(counted => counted.Progress.TotalSlots));

    /// <summary>
    /// The quests decide, because the game gives its deeds other levels: with them Angmar would be 43 to 60 and not
    /// 43 to 50. The deeds decide only where there is no quest.
    /// </summary>
    private static CatalogLevels? LevelsOf(Category[] categories)
    {
        bool hasOnlyDeeds = HasOnlyDeeds(categories);

        return CatalogLevels.Of(categories
            .Where(category => category.IsQuest || hasOnlyDeeds)
            .SelectMany(category => category.Levels)
            .Where(count => count.Level is not null)
            .Select(count => (count.Level!.Value, count.Entries)));
    }

    private static bool HasOnlyDeeds(Category[] categories) => !categories.Any(category => category.IsQuest);

    private static bool IsSameName(string name, string other) =>
        CatalogCategoryPlaces.Fold(name) == CatalogCategoryPlaces.Fold(other);

    private sealed record Category(
        string Kind,
        string Name,
        CatalogCategoryPlace Place,
        IReadOnlyList<CatalogCategoryCount> Levels,
        CatalogEntryCounts Progress)
    {
        public bool IsQuest => Kind == nameof(CatalogKind.Quest);
    }

    private sealed record Row(CatalogCategoryRowResponse Response, CatalogLevels? Levels, bool HasOnlyDeeds);
}

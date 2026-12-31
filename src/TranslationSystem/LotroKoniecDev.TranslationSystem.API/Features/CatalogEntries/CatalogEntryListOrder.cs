using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.QueriesSorting;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The order of the catalog list (spec 0008): category, level, name and DID. The keys a caller names go first,
/// and these stay behind them. An entry with no category or no level comes after the others, in both directions.
/// The DID is unique inside one kind, and a list always shows one kind.
/// </summary>
internal static class CatalogEntryListOrder
{
    private static readonly SortKey<CatalogEntryReadModel> Category = new(
        row => row.Category!,
        HasNoValue: row => row.Category == null);

    /// <summary>
    /// A level below zero is a code, not a level (spec 0008). It counts as no level, so all of those are one group.
    /// </summary>
    private static readonly SortKey<CatalogEntryReadModel> Level = new(
        row => (row.Level < 0 ? null : row.Level)!,
        HasNoValue: row => row.Level == null || row.Level < 0);

    private static readonly SortKey<CatalogEntryReadModel> Name = new(row => row.Name);
    private static readonly SortKey<CatalogEntryReadModel> Did = new(row => row.Did);

    /// <summary>
    /// The same value for every row, because the database does not know the progress. EF Core leaves such a key out of
    /// the order, and <see cref="SortByProgress"/> adds the progress afterwards.
    /// </summary>
    private static readonly SortKey<CatalogEntryReadModel> Progress = new(_ => 0);

    /// <summary>
    /// True when the order needs the progress of every entry.
    /// </summary>
    public static bool NeedsProgress(string? sort) =>
        SortParser.Parse(sort).Any(item => KnownKeyOf(item) == CatalogEntrySortKeys.Progress);

    public static IQueryable<CatalogEntryReadModel> Sort(IQueryable<CatalogEntryReadModel> entries, string? sort) =>
        entries.ApplyMultipleSorting(sort, KeyOf, Category, Level, Name, Did);

    /// <summary>
    /// Adds the progress to rows that <see cref="Sort"/> already put in the order of the other keys. Rows that are
    /// equal in every key before the progress stand next to each other, and only their order changes. So nothing
    /// here decides which of two names or categories comes first: only the database knows its own order of texts.
    /// </summary>
    public static IEnumerable<CatalogEntryListRow> SortByProgress(
        IEnumerable<CatalogEntryListRow> rows,
        string? sort,
        Func<CatalogEntryListRow, double> approvedShare)
    {
        List<SortItem> items = [.. SortParser.Parse(sort)];
        int progressAt = items.FindIndex(item => KnownKeyOf(item) == CatalogEntrySortKeys.Progress);
        if (progressAt < 0)
        {
            return rows;
        }

        HashSet<string> keysBefore = [.. items.Take(progressAt).Select(KnownKeyOf)];
        bool ascending = items[progressAt].Operand is SortOperand.Asc;

        // LINQ keeps the order of the groups and the order of equal rows, in both directions.
        return rows
            .GroupBy(row => (
                Category: keysBefore.Contains(CatalogEntrySortKeys.Category) ? row.Category : null,
                Level: keysBefore.Contains(CatalogEntrySortKeys.Level) && row.Level >= 0 ? row.Level : null,
                Name: keysBefore.Contains(CatalogEntrySortKeys.Name) ? row.Name : null))
            .SelectMany(group => ascending ? group.OrderBy(approvedShare) : group.OrderByDescending(approvedShare));
    }

    private static SortKey<CatalogEntryReadModel> KeyOf(string propertyName) =>
        KnownKeyOf(propertyName) switch
        {
            CatalogEntrySortKeys.Name => Name,
            CatalogEntrySortKeys.Level => Level,
            CatalogEntrySortKeys.Progress => Progress,
            _ => Category
        };

    private static string KnownKeyOf(SortItem item) => KnownKeyOf(item.PropertyName);

    /// <summary>An unknown key falls back to the category, so a typo still returns a list.</summary>
    private static string KnownKeyOf(string propertyName) =>
        propertyName.ToLowerInvariant() switch
        {
            CatalogEntrySortKeys.Name => CatalogEntrySortKeys.Name,
            CatalogEntrySortKeys.Level => CatalogEntrySortKeys.Level,
            CatalogEntrySortKeys.Progress => CatalogEntrySortKeys.Progress,
            _ => CatalogEntrySortKeys.Category
        };
}

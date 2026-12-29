using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.QueriesSorting;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The order of the catalog list (spec 0008): category, level, name and DID. The keys a caller names go first,
/// and these stay behind them. An entry with no category or no level comes after the others, in both directions.
/// The DID is unique inside one kind, and a list always shows one kind.
/// </summary>
internal static class CatalogEntryListOrder
{
    private const string ProgressKey = "progress";

    private static readonly SortKey<CatalogEntrySortRow> Category = new(
        row => row.Entry.Category!,
        HasNoValue: row => row.Entry.Category == null);

    /// <summary>
    /// A level below zero is a code, not a level (spec 0008). It counts as no level, so all of those are one group.
    /// </summary>
    private static readonly SortKey<CatalogEntrySortRow> Level = new(
        row => (row.Entry.Level < 0 ? null : row.Entry.Level)!,
        HasNoValue: row => row.Entry.Level == null || row.Entry.Level < 0);

    private static readonly SortKey<CatalogEntrySortRow> Name = new(row => row.Entry.Name);
    private static readonly SortKey<CatalogEntrySortRow> Did = new(row => row.Entry.Did);
    private static readonly SortKey<CatalogEntrySortRow> Progress = new(row => row.ApprovedShare!);

    /// <summary>
    /// True when the order needs <see cref="CatalogEntrySortRow.ApprovedShare"/> of every entry.
    /// </summary>
    public static bool NeedsProgress(string? sort) =>
        SortParser.Parse(sort).Any(item => item.PropertyName.Equals(ProgressKey, StringComparison.OrdinalIgnoreCase));

    public static IQueryable<CatalogEntrySortRow> Sort(IQueryable<CatalogEntrySortRow> rows, string? sort) =>
        rows.ApplyMultipleSorting(sort, KeyOf, [Category, Level, Name, Did]);

    /// <summary>An unknown key falls back to the category, so a typo still returns a list.</summary>
    private static SortKey<CatalogEntrySortRow> KeyOf(string propertyName) =>
        propertyName.ToLowerInvariant() switch
        {
            "name" => Name,
            "level" => Level,
            ProgressKey => Progress,
            _ => Category
        };
}

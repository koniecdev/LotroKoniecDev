using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.Frontend.Components.Pages.Dashboard;

/// <summary>
/// The progress of one level range of the zones, or of one other group of the catalog (spec 0008, #372). Kept out of
/// the razor file so the sums can be unit-tested without rendering.
/// </summary>
internal sealed record DashboardCatalogRow
{
    public string Label { get; }

    /// <summary>Only on a level range that has them.</summary>
    public string? Lands { get; }

    /// <summary>The quests and the deeds together.</summary>
    public int Entries { get; }

    public CatalogProgressView Progress { get; }

    /// <summary>The place of this row on the start page of the catalog.</summary>
    public string Address { get; }

    /// <summary>In the order of the start page, which the API already sends.</summary>
    public static IReadOnlyList<DashboardCatalogRow> From(IReadOnlyCollection<CatalogCategoryGroupResponse> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);

        return [.. groups.SelectMany(group => group.Group is CatalogCategoryGroup.Zones ? OfTheRanges(group) : [OfAGroup(group)])];
    }

    private DashboardCatalogRow(
        string label,
        string? lands,
        string elementId,
        IEnumerable<CatalogCategoryRowResponse> rows)
    {
        // The numbers of a zone already hold its parts, so the parts stay out.
        CatalogCategoryNumbersResponse[] numbers = [.. rows.SelectMany(row => row.Kinds)];

        Label = label;
        Lands = lands;
        Entries = numbers.Sum(kind => kind.Entries);
        Progress = CatalogProgressView.From(numbers.Sum(kind => kind.Approved), numbers.Sum(kind => kind.TotalSlots));
        Address = $"{CatalogListQuery.PagePath}#{elementId}";
    }

    private static IEnumerable<DashboardCatalogRow> OfTheRanges(CatalogCategoryGroupResponse zones) =>
        zones.Rows.GroupBy(
            zone => zone.LevelRange,
            (range, ofTheRange) => new DashboardCatalogRow(
                CatalogGroupDisplay.Label(range),
                CatalogGroupDisplay.Lands(range),
                CatalogGroupDisplay.ElementId(range),
                ofTheRange));

    private static DashboardCatalogRow OfAGroup(CatalogCategoryGroupResponse group) =>
        new(CatalogGroupDisplay.Label(group.Group), lands: null, CatalogGroupDisplay.ElementId(group.Group), group.Rows);
}

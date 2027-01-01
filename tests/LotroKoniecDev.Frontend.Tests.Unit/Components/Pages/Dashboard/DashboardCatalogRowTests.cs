using LotroKoniecDev.Frontend.Components.Pages.Dashboard;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Dashboard;

public sealed class DashboardCatalogRowTests
{
    [Fact]
    public void From_AZoneWithParts_CountsItsNumbersOnce()
    {
        // Arrange
        CatalogCategoryRowResponse moria = new(
            "Moria", CatalogLevelRange.UpTo65, 50, 60, [Numbers("Quest", 30, 10, 200), Numbers("Deed", 12, 5, 100)],
            [
                new CatalogCategoryRowResponse("The Great Delving", null, 50, 50, [Numbers("Quest", 20, 7, 150)], []),
                new CatalogCategoryRowResponse("Moria", null, 55, 60, [Numbers("Quest", 10, 3, 50), Numbers("Deed", 12, 5, 100)], [])
            ]);

        // Act
        DashboardCatalogRow row = DashboardCatalogRow.From([Zones(moria)]).ShouldHaveSingleItem();

        // Assert
        row.Entries.ShouldBe(42);
        row.Progress.ApprovedPercent.ShouldBe(5);
    }

    [Fact]
    public void From_ZonesOfOneRange_AddsThemUpAndKeepsTheOtherRangeApart()
    {
        // Act
        IReadOnlyList<DashboardCatalogRow> rows = DashboardCatalogRow.From(
        [
            Zones(
                Row("Shire", CatalogLevelRange.UpTo50, Numbers("Quest", 100, 30, 100)),
                Row("Angmar", CatalogLevelRange.UpTo50, Numbers("Quest", 50, 0, 100), Numbers("Deed", 7, 20, 300)),
                Row("Dunland", CatalogLevelRange.UpTo95, Numbers("Quest", 9, 1, 4)))
        ]);

        // Assert
        rows.Select(row => (row.Label, row.Lands, row.Entries, row.Progress.ApprovedPercent)).ShouldBe(
        [
            ("Poziom 1–50", "Eriador", 157, 10),
            ("Poziom 66–95", "Dunland, Rohan", 9, 25)
        ]);
    }

    [Fact]
    public void From_AZoneWithNoLevel_GetsARowOfItsOwn()
    {
        // Act
        IReadOnlyList<DashboardCatalogRow> rows = DashboardCatalogRow.From(
        [
            Zones(
                Row("Umbar", CatalogLevelRange.From140, Numbers("Quest", 3, 0, 10)),
                Row("Nowhere", range: null, Numbers("Quest", 2, 1, 2)))
        ]);

        // Assert
        rows.Select(row => (row.Label, row.Lands, row.Entries, row.Address)).ShouldBe(
        [
            ("Od poziomu 140", "King's Gondor, Umbar, Harad, Draugardh", 3, "/catalog#range-From140"),
            ("Bez poziomu", null, 2, "/catalog#range-none")
        ]);
    }

    [Fact]
    public void From_AnotherGroup_AddsUpAllItsRowsInOneRow()
    {
        // Act
        DashboardCatalogRow row = DashboardCatalogRow.From(
        [
            new CatalogCategoryGroupResponse(
                CatalogCategoryGroup.Story,
                [
                    Row("Vol. I, Book 9", range: null, Numbers("Quest", 11, 2, 40)),
                    Row("Vol. I, Book 10", range: null, Numbers("Quest", 12, 2, 40), Numbers("Deed", 1, 0, 20))
                ])
        ]).ShouldHaveSingleItem();

        // Assert
        (row.Label, row.Lands, row.Entries, row.Address).ShouldBe(("Fabuła", null, 24, "/catalog#group-Story"));
        row.Progress.ApprovedPercent.ShouldBe(4);
    }

    /// <summary>The start page puts two categories of one kind under one name when the game writes the name twice.</summary>
    [Fact]
    public void From_ARowWithTwoNumbersOfOneKind_AddsBoth()
    {
        // Act
        DashboardCatalogRow row = DashboardCatalogRow.From(
        [
            new CatalogCategoryGroupResponse(
                CatalogCategoryGroup.Festivals,
                [Row("Yule", range: null, Numbers("Quest", 5, 10, 50), Numbers("Quest", 6, 30, 50))])
        ]).ShouldHaveSingleItem();

        // Assert
        row.Entries.ShouldBe(11);
        row.Progress.ApprovedPercent.ShouldBe(40);
    }

    /// <summary>All of a small zone and nothing of a big one is not half of both.</summary>
    [Theory]
    [InlineData(1, 1, 0, 99, 1)]
    [InlineData(1, 1, 0, 4_000, 1)]
    [InlineData(0, 1, 0, 4_000, 0)]
    [InlineData(4_000, 4_000, 0, 1, 99)]
    [InlineData(4_000, 4_000, 1, 1, 100)]
    public void From_ThePercent_ComesFromTheSumAndNeverLooksDoneOrUntouchedTooEarly(
        int approvedOfOne, int totalOfOne, int approvedOfTheOther, int totalOfTheOther, int expected)
    {
        // Act
        DashboardCatalogRow row = DashboardCatalogRow.From(
        [
            Zones(
                Row("Shire", CatalogLevelRange.UpTo50, Numbers("Quest", 1, approvedOfOne, totalOfOne)),
                Row("Angmar", CatalogLevelRange.UpTo50, Numbers("Quest", 1, approvedOfTheOther, totalOfTheOther)))
        ]).ShouldHaveSingleItem();

        // Assert
        row.Progress.ApprovedPercent.ShouldBe(expected);
    }

    /// <summary>Right after an import nobody counted the texts yet.</summary>
    [Fact]
    public void From_AGroupWithNoTextsToTranslate_KeepsItsNumberOfEntries()
    {
        // Act
        DashboardCatalogRow row = DashboardCatalogRow.From(
        [
            new CatalogCategoryGroupResponse(CatalogCategoryGroup.PvP, [Row("Ettenmoors", range: null, Numbers("Quest", 8, 0, 0))])
        ]).ShouldHaveSingleItem();

        // Assert
        row.Entries.ShouldBe(8);
        row.Progress.HasTextsToTranslate.ShouldBeFalse();
    }

    [Fact]
    public void From_EveryRangeAndGroup_KeepsTheOrderOfTheStartPage()
    {
        // Arrange
        CatalogCategoryGroupResponse[] groups =
        [
            .. Enum.GetValues<CatalogCategoryGroup>().Select(group => new CatalogCategoryGroupResponse(
                group,
                group is CatalogCategoryGroup.Zones
                    ? [.. Enum.GetValues<CatalogLevelRange>().Select(range => Row($"{range}", range, Numbers("Quest", 1, 0, 1)))]
                    : [Row($"{group}", range: null, Numbers("Quest", 1, 0, 1))]))
        ];

        // Act
        IReadOnlyList<DashboardCatalogRow> rows = DashboardCatalogRow.From(groups);

        // Assert
        rows.Select(row => row.Label).ShouldBe(
        [
            "Poziom 1–50", "Poziom 51–65", "Poziom 66–95", "Poziom 96–105", "Poziom 106–129", "Poziom 130–139", "Od poziomu 140",
            "Fabuła", "Instancje i rajdy", "Misje i potyczki", "Klasy i rasy", "Frakcje", "Rzemiosło", "Festyny", "PvP", "Pozostałe"
        ]);
    }

    [Fact]
    public void From_AnEmptyCatalog_GivesNoRow()
    {
        DashboardCatalogRow.From([]).ShouldBeEmpty();
    }

    [Fact]
    public void From_WithNoGroups_Throws()
    {
        Should.Throw<ArgumentNullException>(() => DashboardCatalogRow.From(null!)).ParamName.ShouldBe("groups");
    }

    private static CatalogCategoryGroupResponse Zones(params CatalogCategoryRowResponse[] zones) =>
        new(CatalogCategoryGroup.Zones, zones);

    private static CatalogCategoryRowResponse Row(
        string name, CatalogLevelRange? range, params CatalogCategoryNumbersResponse[] numbers) =>
        new(name, range, LowestLevel: null, HighestLevel: null, numbers, []);

    private static CatalogCategoryNumbersResponse Numbers(string kind, int entries, int approved, int totalSlots) =>
        new(kind, Category: null, entries, approved, totalSlots);
}

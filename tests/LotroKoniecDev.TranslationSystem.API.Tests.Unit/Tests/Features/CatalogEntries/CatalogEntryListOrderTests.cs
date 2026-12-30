using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

/// <summary>
/// The rows come in as the database orders them without the progress. That this gives the order the database itself
/// would give with the progress is in <c>ListCatalogEntriesTests</c>, over a real database.
/// </summary>
public sealed class CatalogEntryListOrderTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("name,level:desc,category,nosuchkey", false)]
    [InlineData("progresses", false)]
    [InlineData("progress", true)]
    [InlineData("name, PROGRESS : desc", true)]
    public void NeedsProgress_AnySort_ShouldBeTrueOnlyWithTheProgressKey(string? sort, bool expected)
    {
        // Act
        bool needsProgress = CatalogEntryListOrder.NeedsProgress(sort);

        // Assert
        needsProgress.ShouldBe(expected);
    }

    [Theory]
    [InlineData("progress", new[] { 5, 2, 3, 1, 4 })]
    [InlineData("progress:desc", new[] { 1, 4, 3, 2, 5 })]
    [InlineData("PROGRESS:desc,name", new[] { 1, 4, 3, 2, 5 })]
    [InlineData("progress,progress:desc", new[] { 5, 2, 3, 1, 4 })]
    public void SortByProgress_WithTheProgressFirst_ShouldOrderEveryRowByItsShare(string sort, int[] expectedDids)
    {
        // Arrange: 1 and 4 have the same share, so they keep the order they came in, in both directions.
        CatalogEntryListRow[] rows = [Row(1), Row(2), Row(3), Row(4), Row(5)];
        double[] shares = [1, 0.2, 0.5, 1, 0];

        // Act
        IEnumerable<CatalogEntryListRow> sorted = CatalogEntryListOrder.SortByProgress(rows, sort, row => shares[row.Did - 1]);

        // Assert
        sorted.Select(row => row.Did).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("category,progress", new[] { 2, 1, 3, 5, 4 })]
    [InlineData("category,progress:desc", new[] { 1, 2, 3, 4, 5 })]
    [InlineData("nosuchkey,progress", new[] { 2, 1, 3, 5, 4 })]
    [InlineData("category,nosuchkey:desc,progress", new[] { 2, 1, 3, 5, 4 })]
    public void SortByProgress_AfterTheCategory_ShouldStayInsideEachCategory(string sort, int[] expectedDids)
    {
        // Arrange: two categories that differ only by letter case, and two rows with none.
        CatalogEntryListRow[] rows =
        [
            Row(1, category: "Shire"), Row(2, category: "Shire"), Row(3, category: "shire"), Row(4), Row(5)
        ];

        // Act
        IEnumerable<CatalogEntryListRow> sorted =
            CatalogEntryListOrder.SortByProgress(rows, sort, row => row.Did is 1 or 4 ? 1 : 0);

        // Assert
        sorted.Select(row => row.Did).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("level,progress", new[] { 2, 1, 6, 4, 3, 5 })]
    [InlineData("level:desc,progress:desc", new[] { 1, 2, 3, 5, 4, 6 })]
    public void SortByProgress_AfterTheLevel_ShouldTakeEveryLevelBelowZeroAsNoLevel(string sort, int[] expectedDids)
    {
        // Arrange: zero is a real level. -1 and -2 are codes (spec 0008).
        CatalogEntryListRow[] rows =
        [
            Row(1, level: 0), Row(2, level: 0), Row(3, level: -1), Row(4, level: null), Row(5, level: -2), Row(6, level: -1)
        ];
        double[] shares = [1, 0, 0.9, 0.5, 0.9, 0.1];

        // Act
        IEnumerable<CatalogEntryListRow> sorted = CatalogEntryListOrder.SortByProgress(rows, sort, row => shares[row.Did - 1]);

        // Assert
        sorted.Select(row => row.Did).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("name:desc,progress", new[] { 2, 1, 4, 3 })]
    [InlineData("name,level,progress", new[] { 2, 1, 3, 4 })]
    [InlineData("name,progress,level", new[] { 2, 1, 4, 3 })]
    public void SortByProgress_AfterTheName_ShouldSplitTheRowsByEveryKeyBeforeIt(string sort, int[] expectedDids)
    {
        // Arrange: 3 and 4 share the name and differ by the level.
        CatalogEntryListRow[] rows =
        [
            Row(1, name: "Bird", level: 5), Row(2, name: "Bird", level: 5),
            Row(3, name: "Baby", level: 5), Row(4, name: "Baby", level: 6)
        ];

        // Act
        IEnumerable<CatalogEntryListRow> sorted =
            CatalogEntryListOrder.SortByProgress(rows, sort, row => row.Did is 1 or 3 ? 1 : 0);

        // Assert
        sorted.Select(row => row.Did).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("name:desc,level")]
    public void SortByProgress_WithNoProgressKey_ShouldKeepTheOrder(string? sort)
    {
        // Arrange
        CatalogEntryListRow[] rows = [Row(2), Row(3), Row(1)];

        // Act
        IEnumerable<CatalogEntryListRow> sorted = CatalogEntryListOrder.SortByProgress(rows, sort, row => row.Did);

        // Assert
        sorted.Select(row => row.Did).ShouldBe([2, 3, 1]);
    }

    private static CatalogEntryListRow Row(int did, string? category = null, int? level = null, string name = "The Bird and Baby") =>
        new(did, category, level, name);
}

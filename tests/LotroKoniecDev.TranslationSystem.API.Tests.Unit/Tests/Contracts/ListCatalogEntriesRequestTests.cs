using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Contracts;

/// <summary>
/// The keys are pinned as text on purpose: they are the API's public option names (#1478).
/// </summary>
public sealed class ListCatalogEntriesRequestTests
{
    [Theory]
    [InlineData(int.MinValue, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void Page_BelowTheFirst_ShouldBecomeTheFirst(int input, int expected)
        => new ListCatalogEntriesRequest(Page: input).Page.ShouldBe(expected);

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(100, 100)]
    [InlineData(101, 100)]
    public void PageSize_OutsideTheLimits_ShouldBecomeTheNearestOne(int input, int expected)
        => new ListCatalogEntriesRequest(PageSize: input).PageSize.ShouldBe(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ToQueryParameters_WithBlankOptions_ShouldWriteOnlyThePaging(string? blank)
    {
        // Arrange
        ListCatalogEntriesRequest request = new(Kind: blank, Category: blank, Zone: blank, Search: blank, Sort: blank);

        // Act
        IReadOnlyList<KeyValuePair<string, string?>> parameters = request.ToQueryParameters();

        // Assert
        parameters.ShouldBe(
        [
            new KeyValuePair<string, string?>("page", "1"),
            new KeyValuePair<string, string?>("pageSize", "50")
        ]);
    }

    [Theory]
    [InlineData(CatalogEntryProgressFilter.Untouched, "Untouched")]
    [InlineData(CatalogEntryProgressFilter.InProgress, "InProgress")]
    [InlineData(CatalogEntryProgressFilter.Complete, "Complete")]
    public void ToQueryParameters_ForAnotherPage_ShouldKeepEveryOptionAndChangeThePage(
        CatalogEntryProgressFilter progress,
        string expectedProgress)
    {
        // Arrange
        ListCatalogEntriesRequest request = new(
            Kind: "Deed",
            Category: "Lore",
            Zone: "Ered Luin",
            Search: " Stout-axe ",
            Progress: progress,
            Sort: "level:desc",
            Page: 2,
            PageSize: 25);

        // Act
        IReadOnlyList<KeyValuePair<string, string?>> parameters = request.ToQueryParameters(7);

        // Assert
        parameters.ShouldBe(
        [
            new KeyValuePair<string, string?>("kind", "Deed"),
            new KeyValuePair<string, string?>("category", "Lore"),
            new KeyValuePair<string, string?>("zone", "Ered Luin"),
            new KeyValuePair<string, string?>("search", " Stout-axe "),
            new KeyValuePair<string, string?>("progress", expectedProgress),
            new KeyValuePair<string, string?>("sort", "level:desc"),
            new KeyValuePair<string, string?>("page", "7"),
            new KeyValuePair<string, string?>("pageSize", "25")
        ]);
    }
}

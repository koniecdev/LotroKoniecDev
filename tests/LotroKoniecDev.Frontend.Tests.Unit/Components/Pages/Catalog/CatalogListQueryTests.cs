using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

public sealed class CatalogListQueryTests
{
    [Fact]
    public void From_WithNoOptions_ListsTheFirstPageOfQuestsInTheDefaultOrder()
    {
        CatalogListQuery query = From();

        query.ToListRequest().ShouldBe(new ListCatalogEntriesRequest(Kind: "Quest", Page: 1, PageSize: 50));
        query.HasFilters.ShouldBeFalse();
    }

    [Fact]
    public void ToListRequest_WithEveryOption_SendsEachOne()
    {
        CatalogListQuery query = From("Deed", "Lore", "Stout-axe", "InProgress", "level:desc", "3", "25");

        query.ToListRequest().ShouldBe(new ListCatalogEntriesRequest(
            "Deed", "Lore", "Stout-axe", CatalogEntryProgressFilter.InProgress, "level:desc", 3, 25));
        query.ToCategoriesRequest().ShouldBe(new ListCatalogCategoriesRequest("Deed"));
    }

    [Theory]
    [InlineData(null, "Quest")]
    [InlineData("  ", "Quest")]
    [InlineData("Deed", "Deed")]
    [InlineData("deed", "Deed")]
    [InlineData(" QUEST ", "Quest")]
    [InlineData("Item", "Item")]
    [InlineData("1", "1")]
    public void From_Kind_KeepsAnUnknownOneAsItIs(string? kind, string expected)
    {
        From(kind: kind).Kind.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("Untouched", CatalogEntryProgressFilter.Untouched)]
    [InlineData(" inprogress ", CatalogEntryProgressFilter.InProgress)]
    [InlineData("COMPLETE", CatalogEntryProgressFilter.Complete)]
    [InlineData("1", null)]
    [InlineData("Untouched,InProgress", null)]
    [InlineData("done", null)]
    public void From_Progress_ReadsOnlyAFiltersName(string? progress, CatalogEntryProgressFilter? expected)
    {
        From(progress: progress).Progress.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("category", null)]
    [InlineData("category:desc", "category:desc")]
    [InlineData("name", "name")]
    [InlineData("Name:DESC", "name:desc")]
    [InlineData("level", "level")]
    [InlineData("progress:desc", "progress:desc")]
    [InlineData("did", null)]
    [InlineData("did:desc", null)]
    [InlineData(":desc", null)]
    [InlineData("name,level", null)]
    public void From_Sort_ReadsOneOfTheFourKeys(string? sort, string? expected)
    {
        From(sort: sort).Sort.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("abc", 1)]
    [InlineData("0", 1)]
    [InlineData("-3", 1)]
    [InlineData("99999999999", 1)]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    public void From_Page_FallsBackToTheFirstOne(string? page, int expected)
    {
        From(page: page).Page.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null, 50)]
    [InlineData("abc", 50)]
    [InlineData("10", 50)]
    [InlineData("1000", 50)]
    [InlineData("25", 25)]
    [InlineData("100", 100)]
    public void From_PageSize_TakesOnlyAnOfferedOne(string? pageSize, int expected)
    {
        From(pageSize: pageSize).PageSize.ShouldBe(expected);
    }

    [Fact]
    public void From_BlankTexts_AreNoFilters()
    {
        CatalogListQuery query = From(category: " ", search: "\t ");

        query.Category.ShouldBeNull();
        query.Search.ShouldBeNull();
        query.HasFilters.ShouldBeFalse();
    }

    [Theory]
    [InlineData("Lore", null, null)]
    [InlineData(null, "axe", null)]
    [InlineData(null, null, "Complete")]
    public void HasFilters_WithAnyOfTheThree_IsTrue(string? category, string? search, string? progress)
    {
        From(category: category, search: search, progress: progress).HasFilters.ShouldBeTrue();
    }

    [Fact]
    public void HasFilters_WithOnlyAKindASortAndAPage_IsFalse()
    {
        From(kind: "Deed", sort: "name", page: "4", pageSize: "25").HasFilters.ShouldBeFalse();
    }

    [Fact]
    public void WithoutCategory_StartsAtTheFirstPageAndKeepsTheRest()
    {
        CatalogListQuery query = From("Deed", "Bree-land", "axe", "Complete", "name:desc", "2", "25");

        query.WithoutCategory().ShouldBe(From("Deed", null, "axe", "Complete", "name:desc", "1", "25"));
    }

    [Fact]
    public void ToPageRelativeUri_WithTheDefaults_LeavesThemOut()
    {
        From().ToPageRelativeUri(1).ShouldBe("/catalog");
        From().ToPageRelativeUri(2).ShouldBe("/catalog?page=2");
    }

    [Fact]
    public void ToPageRelativeUri_WithEveryOption_KeepsThemAll()
    {
        CatalogListQuery query = From("Deed", "Łąki & lasy", "Stout axe", "InProgress", "level:desc", "3", "25");

        query.ToPageRelativeUri(4).ShouldBe(
            "/catalog?kind=Deed&category=%C5%81%C4%85ki%20%26%20lasy&search=Stout%20axe&progress=InProgress"
            + "&sort=level%3Adesc&page=4&pageSize=25");
    }

    [Fact]
    public void EveryLink_WithAKindThePageDoesNotKnow_KeepsIt()
    {
        CatalogListQuery query = From(kind: "Item");

        query.ToPageRelativeUri(2).ShouldBe("/catalog?kind=Item&page=2");
        query.ToSortRelativeUri(CatalogEntrySortKeys.Name).ShouldBe("/catalog?kind=Item&sort=name");
    }

    [Theory]
    [InlineData(null, CatalogEntrySortKeys.Category, "/catalog?sort=category%3Adesc")]
    [InlineData("category:desc", CatalogEntrySortKeys.Category, "/catalog")]
    [InlineData(null, CatalogEntrySortKeys.Name, "/catalog?sort=name")]
    [InlineData("name", CatalogEntrySortKeys.Name, "/catalog?sort=name%3Adesc")]
    [InlineData("name:desc", CatalogEntrySortKeys.Name, "/catalog?sort=name")]
    [InlineData("name:desc", CatalogEntrySortKeys.Level, "/catalog?sort=level")]
    [InlineData("name", CatalogEntrySortKeys.Category, "/catalog")]
    public void ToSortRelativeUri_GoesUpFirstAndThenTheOtherWay(string? sort, string sortKey, string expected)
    {
        From(sort: sort).ToSortRelativeUri(sortKey).ShouldBe(expected);
    }

    [Fact]
    public void ToSortRelativeUri_KeepsTheFiltersAndStartsAtTheFirstPage()
    {
        CatalogListQuery query = From("Deed", "Lore", "axe", "Complete", null, "7", "100");

        query.ToSortRelativeUri(CatalogEntrySortKeys.Progress).ShouldBe(
            "/catalog?kind=Deed&category=Lore&search=axe&progress=Complete&sort=progress&pageSize=100");
    }

    [Theory]
    [InlineData(null, CatalogEntrySortKeys.Category, "ascending")]
    [InlineData(null, CatalogEntrySortKeys.Name, null)]
    [InlineData("category:desc", CatalogEntrySortKeys.Category, "descending")]
    [InlineData("name", CatalogEntrySortKeys.Name, "ascending")]
    [InlineData("name", CatalogEntrySortKeys.Category, null)]
    [InlineData("progress:desc", CatalogEntrySortKeys.Progress, "descending")]
    public void AriaSortOf_MarksOnlyTheSortedColumn(string? sort, string sortKey, string? expected)
    {
        From(sort: sort).AriaSortOf(sortKey).ShouldBe(expected);
    }

    [Fact]
    public void AddStateTo_WithEveryOption_AddsEachOneButTheKind()
    {
        CatalogListQuery query = From("Deed", "Lore", "Stout-axe & co", "InProgress", "level:desc", "3", "25");

        query.AddStateTo("/catalog/Deed/5")
            .ShouldBe("/catalog/Deed/5?category=Lore&search=Stout-axe%20%26%20co&progress=InProgress&sort=level%3Adesc&page=3&pageSize=25");
    }

    [Fact]
    public void AddStateTo_ForTheDefaultList_AddsNothing()
    {
        From().AddStateTo("/catalog/Quest/5").ShouldBe("/catalog/Quest/5");
    }

    [Fact]
    public void FromPageQuery_ReadsBackEveryOptionThatAddStateToWrote()
    {
        CatalogListQuery query = From("Deed", "Lore", "Stout-axe & co", "InProgress", "level:desc", "3", "25");

        CatalogListQuery.FromPageQuery("Deed", query.AddStateTo("https://lotro-translator.pl/catalog/Deed/5")).ShouldBe(query);
    }

    /// <summary>The kind of the page wins, and a repeated name counts once, as Blazor binds it.</summary>
    [Theory]
    [InlineData("?kind=Quest")]
    [InlineData("?progress=done&sort=xp&page=abc&pageSize=7")]
    [InlineData("?page=1&page=9")]
    [InlineData("#?search=axe")]
    public void FromPageQuery_WithNothingItCanRead_IsTheDefaultListOfTheKind(string addressEnd)
    {
        CatalogListQuery.FromPageQuery("Deed", $"/catalog/Deed/5{addressEnd}").ShouldBe(From("Deed"));
    }

    private static CatalogListQuery From(
        string? kind = null,
        string? category = null,
        string? search = null,
        string? progress = null,
        string? sort = null,
        string? page = null,
        string? pageSize = null) =>
        CatalogListQuery.From(kind, category, search, progress, sort, page, pageSize);
}

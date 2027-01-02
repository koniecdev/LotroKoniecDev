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
        CatalogListQuery query = From("Deed", "Lore", "Ered Luin", "Stout-axe", "InProgress", "level:desc", "3", "25");

        query.ToListRequest().ShouldBe(new ListCatalogEntriesRequest(
            "Deed", "Lore", "Ered Luin", "Stout-axe", CatalogEntryProgressFilter.InProgress, "level:desc", 3, 25));
    }

    [Theory]
    [InlineData(null, "Quest")]
    [InlineData("  ", "Quest")]
    [InlineData("Deed", "Deed")]
    [InlineData("deed", "Deed")]
    [InlineData(" QUEST ", "Quest")]
    [InlineData("item", "Item")]
    [InlineData("NewerKind", "NewerKind")]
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
        CatalogListQuery query = From(category: " ", zone: " ", search: "\t ");

        query.Category.ShouldBeNull();
        query.Zone.ShouldBeNull();
        query.ChosenName.ShouldBeNull();
        query.Search.ShouldBeNull();
        query.HasFilters.ShouldBeFalse();
    }

    [Theory]
    [InlineData("Lore", null, null, null)]
    [InlineData(null, "Shire", null, null)]
    [InlineData(null, null, "axe", null)]
    [InlineData(null, null, null, "Complete")]
    public void HasFilters_WithAnyOfTheFour_IsTrue(string? category, string? zone, string? search, string? progress)
    {
        From(category: category, zone: zone, search: search, progress: progress).HasFilters.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, "Shire", "Shire")]
    [InlineData("Moria: The Great Delving", null, "Moria: The Great Delving")]
    [InlineData("Moria: The Great Delving", "Moria", "Moria: The Great Delving")]
    public void ChosenName_WithACategoryAndAZone_IsTheNarrowerOne(string? category, string? zone, string expected)
    {
        From(category: category, zone: zone).ChosenName.ShouldBe(expected);
    }

    [Fact]
    public void HasFilters_WithOnlyAKindASortAndAPage_IsFalse()
    {
        From(kind: "Deed", sort: "name", page: "4", pageSize: "25").HasFilters.ShouldBeFalse();
    }

    [Fact]
    public void ToClearedRelativeUri_KeepsTheKindAndTheChosenNameOnly()
    {
        From("Deed", null, "Shire", "axe", "Complete", "name:desc", "2", "25").ToClearedRelativeUri()
            .ShouldBe("/catalog?kind=Deed&zone=Shire");
        From(category: "Mission", search: "axe").ToClearedRelativeUri().ShouldBe("/catalog?kind=Quest&category=Mission");
        From().ToClearedRelativeUri().ShouldBe("/catalog?kind=Quest");
    }

    [Theory]
    [InlineData("Quest", null, null, "/catalog")]
    [InlineData("deed", "Lore", null, "/catalog")]
    [InlineData("Quest", null, "Shire", "/catalog")]
    [InlineData("Item", null, null, null)]
    [InlineData("Item", "Quest Item", null, "/catalog?kind=Item")]
    [InlineData("Item", null, "Shire", "/catalog?kind=Item")]
    [InlineData("NewerKind", null, null, null)]
    [InlineData("NewerKind", "Lore", null, "/catalog?kind=NewerKind")]
    public void ToOtherChoiceRelativeUri_LeadsToTheStartPageOnlyForAKindThatIsThere(
        string kind, string? category, string? zone, string? expected)
    {
        From(kind, category, zone, search: "axe", sort: "name").ToOtherChoiceRelativeUri().ShouldBe(expected);
    }

    [Theory]
    [InlineData("Quest", null, null)]
    [InlineData("Deed", null, null)]
    [InlineData("Item", null, "/catalog?kind=Item&category=Armour%3A%20Head")]
    [InlineData("Item", "Quest Item", null)]
    [InlineData("NewerKind", null, "/catalog?kind=NewerKind&category=Armour%3A%20Head")]
    public void ToCategoryRelativeUri_LeadsToTheWholeListOfACategoryThatTheStartPageDoesNotHave(
        string kind, string? category, string? expected)
    {
        From(kind, category, search: "axe", progress: "Untouched", sort: "name", page: "3", pageSize: "100").ToCategoryRelativeUri("Armour: Head").ShouldBe(expected);
    }

    [Fact]
    public void Of_ARowOfTheStartPage_AsksForTheWholeZoneOrForTheOneCategory()
    {
        // Arrange: the numbers of a zone name no category.
        CatalogCategoryRowResponse zone = new("Mûr Ghala", null, null, null, [], []);
        CatalogCategoryNumbersResponse deeds = new("Deed", Category: null, Entries: 1, Approved: 0, TotalSlots: 1);

        // Act & Assert
        CatalogListQuery.Of(zone, deeds).ShouldBe(From("Deed", zone: "Mûr Ghala"));
        CatalogListQuery.Of(zone, deeds with { Category = "Mûr Ghala Bounty" }).ShouldBe(From("Deed", category: "Mûr Ghala Bounty"));
    }

    /// <summary>An address with no option at all is the start page (#1974), so the kind always stands in it.</summary>
    [Fact]
    public void ToPageRelativeUri_WithTheDefaults_LeavesOutEverythingButTheKind()
    {
        From().ToPageRelativeUri(1).ShouldBe("/catalog?kind=Quest");
        From().ToPageRelativeUri(2).ShouldBe("/catalog?kind=Quest&page=2");
        CatalogListQuery.OfKind("Deed").ToPageRelativeUri(1).ShouldBe("/catalog?kind=Deed");
    }

    [Fact]
    public void ToPageRelativeUri_WithEveryOption_KeepsThemAll()
    {
        CatalogListQuery query = From("Deed", "Łąki & lasy", "Mûr Ghala", "Stout axe", "InProgress", "level:desc", "3", "25");

        query.ToPageRelativeUri(4).ShouldBe(
            "/catalog?kind=Deed&category=%C5%81%C4%85ki%20%26%20lasy&zone=M%C3%BBr%20Ghala&search=Stout%20axe&progress=InProgress"
            + "&sort=level%3Adesc&page=4&pageSize=25");
    }

    [Fact]
    public void EveryLink_WithAKindThePageDoesNotKnow_KeepsIt()
    {
        CatalogListQuery query = From(kind: "NewerKind");

        query.ToPageRelativeUri(2).ShouldBe("/catalog?kind=NewerKind&page=2");
        query.ToSortRelativeUri(CatalogEntrySortKeys.Name).ShouldBe("/catalog?kind=NewerKind&sort=name");
    }

    [Theory]
    [InlineData(null, CatalogEntrySortKeys.Category, "/catalog?kind=Quest&sort=category%3Adesc")]
    [InlineData("category:desc", CatalogEntrySortKeys.Category, "/catalog?kind=Quest")]
    [InlineData(null, CatalogEntrySortKeys.Name, "/catalog?kind=Quest&sort=name")]
    [InlineData("name", CatalogEntrySortKeys.Name, "/catalog?kind=Quest&sort=name%3Adesc")]
    [InlineData("name:desc", CatalogEntrySortKeys.Name, "/catalog?kind=Quest&sort=name")]
    [InlineData("name:desc", CatalogEntrySortKeys.Level, "/catalog?kind=Quest&sort=level")]
    [InlineData("name", CatalogEntrySortKeys.Category, "/catalog?kind=Quest")]
    public void ToSortRelativeUri_GoesUpFirstAndThenTheOtherWay(string? sort, string sortKey, string expected)
    {
        From(sort: sort).ToSortRelativeUri(sortKey).ShouldBe(expected);
    }

    [Fact]
    public void ToSortRelativeUri_KeepsTheFiltersAndStartsAtTheFirstPage()
    {
        CatalogListQuery query = From("Deed", "Lore", "Shire", "axe", "Complete", null, "7", "100");

        query.ToSortRelativeUri(CatalogEntrySortKeys.Progress).ShouldBe(
            "/catalog?kind=Deed&category=Lore&zone=Shire&search=axe&progress=Complete&sort=progress&pageSize=100");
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
        CatalogListQuery query = From("Deed", "Lore", "Shire", "Stout-axe & co", "InProgress", "level:desc", "3", "25");

        query.AddStateTo("/catalog/Deed/5")
            .ShouldBe("/catalog/Deed/5?category=Lore&zone=Shire&search=Stout-axe%20%26%20co&progress=InProgress&sort=level%3Adesc&page=3&pageSize=25");
    }

    [Fact]
    public void AddStateTo_ForTheDefaultList_AddsNothing()
    {
        From().AddStateTo("/catalog/Quest/5").ShouldBe("/catalog/Quest/5");
    }

    [Fact]
    public void FromPageQuery_ReadsBackEveryOptionThatAddStateToWrote()
    {
        CatalogListQuery query = From("Deed", "Lore", "Shire", "Stout-axe & co", "InProgress", "level:desc", "3", "25");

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

    [Fact]
    public void Of_WithNoRowOrNoNumbers_Throws()
    {
        CatalogCategoryRowResponse zone = new("Shire", null, null, null, [], []);
        CatalogCategoryNumbersResponse quests = new("Quest", Category: null, Entries: 1, Approved: 0, TotalSlots: 1);

        Should.Throw<ArgumentNullException>(() => CatalogListQuery.Of(null!, quests)).ParamName.ShouldBe("row");
        Should.Throw<ArgumentNullException>(() => CatalogListQuery.Of(zone, null!)).ParamName.ShouldBe("numbers");
    }

    private static CatalogListQuery From(
        string? kind = null,
        string? category = null,
        string? zone = null,
        string? search = null,
        string? progress = null,
        string? sort = null,
        string? page = null,
        string? pageSize = null) =>
        CatalogListQuery.From(kind, category, zone, search, progress, sort, page, pageSize);
}

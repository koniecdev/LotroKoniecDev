using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using CatalogComponent = LotroKoniecDev.Frontend.Components.Pages.Catalog.Catalog;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

/// <summary>
/// The start page of the catalog over a stubbed API (#1974). The places, the levels and the order come from the API,
/// and what the search script does is in the browser flow.
/// </summary>
public sealed class CatalogStartTests : BunitContext
{
    private static readonly CatalogCategoryRowResponse Angmar = new(
        "Angmar", CatalogLevelRange.UpTo50, 43, 50, [Numbers("Quest", null, 209, 12, 100), Numbers("Deed", null, 127, 0, 300)], []);

    private static readonly CatalogCategoryRowResponse Moria = new(
        "Moria", CatalogLevelRange.UpTo65, 52, 60, [Numbers("Quest", null, 438), Numbers("Deed", null, 65)],
        [
            new CatalogCategoryRowResponse("The Great Delving", null, 50, 50, [Numbers("Quest", "Moria: The Great Delving", 34)], []),
            new CatalogCategoryRowResponse("Moria", null, null, null, [Numbers("Quest", "Moria", 9), Numbers("Deed", "Moria", 65)], [])
        ]);

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();
    private readonly List<string> _askedForGroups = [];

    [Theory]
    [InlineData("")]
    [InlineData("?search=")]
    [InlineData("?kind=&zone=%20&category=&search=&progress=&sort=&page=&pageSize=")]
    [InlineData("?utm_source=discord")]
    public void Render_WithNoOptionOfTheList_ShowsTheStartPage(string query)
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones, [Angmar]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open(query);

        // Assert
        component.FindAll("[data-catalog-group]").ShouldHaveSingleItem();
        component.FindAll("table, #kind").ShouldBeEmpty();
        _askedForGroups.ShouldBe([StubDiscoveryCache.HrefFor(Rels.CatalogCategories)]);
    }

    [Theory]
    [InlineData("?kind=Quest")]
    [InlineData("?kind=Hobbit")]
    [InlineData("?zone=Shire")]
    [InlineData("?category=Shire")]
    [InlineData("?search=bird")]
    [InlineData("?progress=Complete")]
    [InlineData("?progress=done")]
    [InlineData("?sort=name")]
    [InlineData("?page=1")]
    [InlineData("?page=abc")]
    [InlineData("?pageSize=25")]
    public void Render_WithAnyOptionOfTheList_ShowsTheListAndAsksForNoGroups(string query)
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones, [Angmar]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open(query);

        // Assert
        component.FindAll("#kind").ShouldHaveSingleItem();
        component.FindAll("[data-catalog-group], [data-catalog-search]").ShouldBeEmpty();
        _askedForGroups.ShouldBeEmpty();
    }

    [Fact]
    public void Render_TheSearchBox_LooksForQuestsWithoutTheScript()
    {
        // Arrange
        StubGroups();

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        IElement form = component.Find("form");
        (form.GetAttribute("method"), form.GetAttribute("action")).ShouldBe(("get", "/catalog"));
        IElement box = form.QuerySelectorAll("input").ShouldHaveSingleItem();
        (box.GetAttribute("name"), box.GetAttribute("autocomplete")).ShouldBe(("search", "off"));
        box.HasAttribute("data-catalog-search").ShouldBeTrue();
        form.QuerySelector("button[type=submit]").ShouldNotBeNull().TextContent.ShouldBe("Szukaj zadania");
    }

    [Fact]
    public void Render_TheWholeLists_LinksToEachKind()
    {
        // Arrange
        StubGroups();

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll(".catalog-whole-lists a").Select(link => (link.TextContent, link.GetAttribute("href"))).ShouldBe(
        [
            ("Wszystkie zadania", "/catalog?kind=Quest"),
            ("Wszystkie czyny", "/catalog?kind=Deed"),
            ("Wszystkie przedmioty", "/catalog?kind=Item")
        ]);
    }

    [Fact]
    public void Render_AZone_ShowsItsLevelsItsNumbersAndTheLinksToItsLists()
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones, [Angmar]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        IElement row = component.FindAll(".catalog-row").ShouldHaveSingleItem();
        row.QuerySelector(".catalog-name").ShouldNotBeNull().TextContent.ShouldBe("Angmar");
        row.QuerySelector(".catalog-levels").ShouldNotBeNull().TextContent.ShouldBe("poziom 43–50");
        row.QuerySelectorAll(".catalog-kind").Length.ShouldBe(2);
        row.QuerySelectorAll("a").Select(link => (link.TextContent, link.GetAttribute("href"))).ShouldBe(
            [("Zadania 209", "/catalog?kind=Quest&zone=Angmar"), ("Czyny 127", "/catalog?kind=Deed&zone=Angmar")]);
        row.QuerySelectorAll("[role=progressbar]").Select(bar => bar.GetAttribute("aria-valuenow")).ShouldBe(["12", "0"]);
        row.QuerySelectorAll(".progress-bar").Select(bar => bar.GetAttribute("style")).ShouldBe(["width: 12%", "width: 0%"]);
        row.QuerySelectorAll(".catalog-percent").Select(percent => percent.TextContent).ShouldBe(["12%", "0%"]);
        component.FindAll("li details").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AZoneWithParts_OpensToTheirOwnNumbersAndLinks()
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones, [Moria]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        IElement zone = component.FindAll("li details").ShouldHaveSingleItem();
        zone.HasAttribute("open").ShouldBeFalse();
        zone.QuerySelector("summary .catalog-name").ShouldNotBeNull().TextContent.ShouldBe("Moria");
        zone.QuerySelectorAll("li").Select(part => part.GetAttribute("data-catalog-name")).ShouldBe(["The Great Delving", "Moria"]);
        zone.QuerySelectorAll(":scope > ul a").Select(link => link.GetAttribute("href")).ShouldBe(
        [
            "/catalog?kind=Quest&category=Moria%3A%20The%20Great%20Delving",
            "/catalog?kind=Quest&category=Moria",
            "/catalog?kind=Deed&category=Moria"
        ]);
    }

    /// <summary>HTML allows only text-level elements and headings in a summary, and a click there opens the zone.</summary>
    [Fact]
    public void Render_TheSummaryOfAZone_HoldsNoBlockElement()
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones, [Moria]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find("li summary").QuerySelectorAll("*").Select(element => element.LocalName).Distinct()
            .ShouldBe(["span", "a"], ignoreOrder: true);
    }

    /// <summary>
    /// Isengard has one category of quests with another name. Its part would show the same numbers, so the zone does
    /// not open, but the search must still find the name.
    /// </summary>
    [Fact]
    public void Render_AZoneWhosePartsShowNothingNew_DoesNotOpenAndCarriesItsCategoriesForTheSearch()
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones,
        [
            new CatalogCategoryRowResponse("Isengard", CatalogLevelRange.UpTo95, 75, 75, [Numbers("Quest", null, 12), Numbers("Deed", null, 3)],
            [
                new CatalogCategoryRowResponse("Nan Curunír", null, 75, 75, [Numbers("Quest", "Isengard: Nan Curunír", 12)], []),
                new CatalogCategoryRowResponse("Isengard", null, 75, 75, [Numbers("Deed", "Isengard", 3)], [])
            ])
        ]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll("li details").ShouldBeEmpty();
        component.FindAll("li").ShouldHaveSingleItem().GetAttribute("data-catalog-name").ShouldBe("Isengard|Isengard: Nan Curunír");
    }

    [Fact]
    public void Render_TheZones_StandUnderTheirLevelRangesWithTheLands()
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones,
            [Angmar, Angmar with { Name = "Eregion" }, Moria, Angmar with { Name = "Nowhere", LevelRange = null, LowestLevel = null, HighestLevel = null }]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll("[data-catalog-range] h3").Select(heading => heading.TextContent)
            .ShouldBe(["Poziom 1–50 · Eriador", "Poziom 51–65 · Moria, Lothlórien, Mirkwood", "Bez poziomu"]);
        component.FindAll("[data-catalog-range]").Select(range => range.QuerySelectorAll(":scope > ul > li").Length).ShouldBe([2, 1, 1]);
        component.FindAll(".catalog-levels").Last().TextContent.ShouldBeEmpty();
    }

    [Fact]
    public void Render_TheGroups_OpensOnlyTheZones()
    {
        // Arrange
        StubGroups(
            new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones, [Angmar]),
            new CatalogCategoryGroupResponse(CatalogCategoryGroup.Story,
                [new CatalogCategoryRowResponse("Epic", null, null, null, [Numbers("Deed", "Epic", 4)], [])]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll("[data-catalog-group]").Select(group => (group.QuerySelector("summary h2")!.TextContent, group.HasAttribute("open")))
            .ShouldBe([("Krainy", true), ("Fabuła", false)]);
        IElement story = component.FindAll("[data-catalog-group]")[1];
        story.QuerySelectorAll("h3").ShouldBeEmpty();
        story.QuerySelectorAll(".catalog-kind").Select(cell => cell.ChildElementCount > 0).ShouldBe([false, true]);
    }

    [Fact]
    public void Render_ANameWithTwoCategoriesOfOneKind_LinksToBoth()
    {
        // Arrange: an update can bring a new spelling while a few quests still carry the old one.
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.PvP,
        [
            new CatalogCategoryRowResponse("Tirith Rhaw", null, 100, 100,
                [Numbers("Quest", "Tirith Rhaw", 1), Numbers("Quest", "Tírith Rhaw", 3)], [])
        ]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll(".catalog-row a").Select(link => (link.TextContent, link.GetAttribute("href"))).ShouldBe(
        [
            ("Zadania 1", "/catalog?kind=Quest&category=Tirith%20Rhaw"),
            ("Zadania 3", "/catalog?kind=Quest&category=T%C3%ADrith%20Rhaw")
        ]);
    }

    [Fact]
    public void Render_ANameNobodyCountedYet_ShowsItsEntriesAndNoBar()
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones,
            [Angmar with { Kinds = [Numbers("Quest", null, 209, approved: 0, totalSlots: 0)] }]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".catalog-kind").TextContent.ShouldBe("Zadania 209");
        component.FindAll("[role=progressbar]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_TheLineForNoMatch_IsHiddenUntilTheScriptShowsIt()
    {
        // Arrange
        StubGroups(new CatalogCategoryGroupResponse(CatalogCategoryGroup.Zones, [Angmar]));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        IElement line = component.Find("[data-catalog-no-name]");
        line.HasAttribute("hidden").ShouldBeTrue();
        line.TextContent.ShouldBe("Nie ma takiej nazwy. Naciśnij Enter, żeby poszukać zadania.");
    }

    [Fact]
    public void Render_AnEmptyCatalog_SaysThatItHasNoDataYet()
    {
        // Arrange
        StubGroups();

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".empty h2").TextContent.ShouldBe("Brak danych");
        component.Find(".empty p").TextContent
            .ShouldBe("Katalog nie ma jeszcze zadań ani czynów. Pojawią się tutaj, gdy administrator je wczyta.");
        component.FindAll("[data-catalog-no-name]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhileTheGroupsLoad_AlreadyShowsTheSearchBoxAndTheWholeLists()
    {
        // Arrange: the first view after a start of the server waits for the first count.
        TaskCompletionSource<ApiResult<CollectionResponse<CatalogCategoryGroupResponse>>> pending = new();
        _client
            .GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".loading-indicator").TextContent.Trim().ShouldBe("Wczytywanie katalogu…");
        component.FindAll("[data-catalog-search]").ShouldHaveSingleItem();
        component.FindAll(".catalog-whole-lists a").Count.ShouldBe(3);
        component.FindAll("[data-catalog-no-name]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheGroupsFail_ShowsTheErrorAndKeepsTheSearchBox()
    {
        // Arrange
        _client
            .GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<CollectionResponse<CatalogCategoryGroupResponse>>(new ProblemDetails()));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".error-message[role=alert]").TextContent.ShouldContain("Nie udało się wczytać krain i grup.");
        component.FindAll("[data-catalog-search]").ShouldHaveSingleItem();
        component.FindAll(".catalog-whole-lists a").Count.ShouldBe(3);
    }

    [Fact]
    public void Render_WhenTheGroupsFailWithAKnownStatus_ShowsItsReason()
    {
        // Arrange
        _client
            .GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<CollectionResponse<CatalogCategoryGroupResponse>>(new ProblemDetails { Status = 429 }));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".error-message .problem-headline").TextContent
            .ShouldBe("Zbyt wiele żądań. Odczekaj chwilę i spróbuj ponownie.");
    }

    public CatalogStartTests()
    {
        _client
            .GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(
                new PaginationResponse<CatalogEntryListItemResponse> { Items = [], Page = 1, PageSize = 50, TotalCount = 0 }));
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries, Rels.CatalogCategories));
        Services.AddScoped<CatalogLoader>();
    }

    private static CatalogCategoryNumbersResponse Numbers(
        string kind, string? category, int entries, int approved = 1, int totalSlots = 10) =>
        new(kind, category, entries, approved, totalSlots);

    private IRenderedComponent<CatalogComponent> Open(string query = "")
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"/catalog{query}");
        return Render<CatalogComponent>();
    }

    private void StubGroups(params CatalogCategoryGroupResponse[] groups) =>
        _client
            .GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(
                Arg.Do<string>(_askedForGroups.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new CollectionResponse<CatalogCategoryGroupResponse> { Items = groups }));
}

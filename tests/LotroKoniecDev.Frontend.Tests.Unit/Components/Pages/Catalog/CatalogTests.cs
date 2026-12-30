using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using CatalogComponent = LotroKoniecDev.Frontend.Components.Pages.Catalog.Catalog;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

/// <summary>
/// The page over a stubbed API: the filters, the empty lists and the failed loads. The addresses it writes are in
/// <see cref="CatalogListQueryTests"/>, and the real answers in the browser flow.
/// </summary>
public sealed class CatalogTests : BunitContext
{
    private static readonly string EntriesHref = StubDiscoveryCache.HrefFor(Rels.CatalogEntries);
    private static readonly string CategoriesHref = StubDiscoveryCache.HrefFor(Rels.CatalogCategories);

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();
    private readonly List<string> _askedForCategories = [];
    private readonly List<string> _askedForEntries = [];

    [Fact]
    public void Render_AnEntry_ShowsItsNameCategoryLevelAndProgress()
    {
        // Arrange
        StubEntries(Entry("The Bird and Baby", "Shire", level: 7, new CatalogEntryProgressResponse(47, 12, 3, 1, 31, 2)));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        IElement[] cells = [.. component.FindAll("tbody tr").ShouldHaveSingleItem().QuerySelectorAll("td")];
        cells.Take(3).Select(cell => cell.TextContent).ShouldBe(["The Bird and Baby", "Shire", "7"]);
        cells[3].QuerySelector("[role=progressbar]").ShouldNotBeNull().GetAttribute("aria-valuenow").ShouldBe("26");
        cells[3].QuerySelector(".progress-bar").ShouldNotBeNull().GetAttribute("style").ShouldBe("width: 26%;");
        cells[3].QuerySelectorAll(".progress-caption").Select(line => line.TextContent.Trim()).ShouldBe(
        [
            "Zatwierdzone: 12 z 47 (26%)",
            "Wersja robocza: 3",
            "Do ponownego sprawdzenia: 1",
            "Brakujące teksty: 2 (nie ma ich w naszym eksporcie z gry)"
        ]);
    }

    [Fact]
    public void Render_TheNameOfAnEntry_LinksToItsPageWithTheStateOfTheList()
    {
        // Arrange
        StubEntries(Entry("The Bird and Baby"));

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?search=bird&page=2");

        // Assert
        IElement link = component.FindAll("tbody a").ShouldHaveSingleItem();
        link.TextContent.ShouldBe("The Bird and Baby");
        link.GetAttribute("href").ShouldBe("/catalog/Quest/1879048439?search=bird&page=2");
    }

    [Fact]
    public void Render_TheNameOfADeed_LinksToThePageOfADeed()
    {
        // Arrange: two kinds can share a DID, so a link with the wrong kind opens another entry (ADR-0086 §3).
        StubEntries(Entry("Stout-axe Lore") with { Kind = "Deed" });

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?kind=Deed");

        // Assert
        component.Find("tbody a").GetAttribute("href").ShouldBe("/catalog/Deed/1879048439");
    }

    [Fact]
    public void Render_AnEntryWithNothingToTranslate_ShowsASentenceAndNoBar()
    {
        // Arrange
        StubEntries(Entry("A developer note", category: null, level: null, new CatalogEntryProgressResponse(0, 0, 0, 0, 0, 0)));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        IElement[] cells = [.. component.Find("tbody tr").QuerySelectorAll("td")];
        cells.Skip(1).Take(2).Select(cell => cell.TextContent).ShouldBe(["—", "—"]);
        cells[3].TextContent.Trim().ShouldBe("Brak tekstów do tłumaczenia");
        cells[3].QuerySelectorAll("[role=progressbar]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AnEntryWithOnlyMissingTexts_DoesNotSayThatNothingNeedsATranslation()
    {
        // Arrange
        StubEntries(Entry("A quest of the next update", "Shire", level: 5, new CatalogEntryProgressResponse(0, 0, 0, 0, 0, 12)));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll("tbody .progress-caption").ShouldHaveSingleItem()
            .TextContent.Trim().ShouldBe("Brakujące teksty: 12 (nie ma ich w naszym eksporcie z gry)");
        component.FindAll("[role=progressbar]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AnEntryWithNoWaitingOrMissingText_ShowsNoOtherCounter()
    {
        // Arrange
        StubEntries(Entry("Quiet", "Shire", level: 1, new CatalogEntryProgressResponse(2, 0, 0, 0, 2, 0)));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll("tbody .progress-caption").ShouldHaveSingleItem()
            .TextContent.Trim().ShouldBe("Zatwierdzone: 0 z 2 (0%)");
    }

    [Fact]
    public void Render_TheForm_OffersTheKindsTheirCategoriesAndTheProgress()
    {
        // Arrange
        StubCategories("Bree-land", "Shire");
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?category=Shire&progress=InProgress&pageSize=25&search=bird");

        // Assert
        OptionsOf(component, "kind").ShouldBe(["Quest: Zadania", "Deed: Czyny"]);
        OptionsOf(component, "category").ShouldBe([": Wszystkie", "Bree-land: Bree-land", "Shire: Shire"]);
        OptionsOf(component, "progress").ShouldBe(
        [
            ": Wszystkie", "Untouched: Nic nie zatwierdzono", "InProgress: Częściowo zatwierdzone",
            "Complete: Wszystko zatwierdzone"
        ]);
        ChosenIn(component, "kind").ShouldBe(["Quest"]);
        ChosenIn(component, "category").ShouldBe(["Shire"]);
        ChosenIn(component, "progress").ShouldBe(["InProgress"]);
        ChosenIn(component, "pageSize").ShouldBe(["25"]);
        component.Find("#search").GetAttribute("value").ShouldBe("bird");
        component.FindAll("form[method=get] input[name=sort]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ASortedList_KeepsTheSortInTheFormAndMarksItsColumn()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?sort=name:desc");

        // Assert
        component.Find("form[method=get] input[name=sort]").GetAttribute("value").ShouldBe("name:desc");
        component.FindAll("thead th").Select(header => header.GetAttribute("aria-sort"))
            .ShouldBe(["descending", null, null, null]);
        component.FindAll("thead th").Select(header => header.TextContent.Trim())
            .ShouldBe(["Nazwa▼", "Kategoria", "Poziom", "Postęp"]);
        component.FindAll("thead a").Select(link => link.GetAttribute("href")).ShouldBe(
            ["/catalog?sort=name", "/catalog", "/catalog?sort=level", "/catalog?sort=progress"]);
    }

    [Fact]
    public void Render_TheDefaultOrder_MarksTheCategory()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll("thead th").Select(header => header.GetAttribute("aria-sort"))
            .ShouldBe([null, "ascending", null, null]);
        component.FindAll("thead th")[1].TextContent.Trim().ShouldBe("Kategoria▲");
    }

    [Fact]
    public void Render_WithACategoryOfAnotherKind_DropsItAndStartsAtTheFirstPage()
    {
        // Arrange
        StubCategories("Lore", "Slayer");
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?kind=Deed&category=Shire&search=axe&page=3");

        // Assert
        _askedForEntries.ShouldBe([$"{EntriesHref}?kind=Deed&search=axe&page=1&pageSize=50"]);
        ChosenIn(component, "category").ShouldBeEmpty();
        OptionsOf(component, "category").ShouldBe([": Wszystkie", "Lore: Lore", "Slayer: Slayer"]);
    }

    [Fact]
    public void Render_WithACategoryInAnotherLetterCase_DropsIt()
    {
        // Arrange: the API compares the whole name, so it would find nothing.
        StubCategories("Shire");
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?category=shire");

        // Assert
        _askedForEntries.ShouldBe([$"{EntriesHref}?kind=Quest&page=1&pageSize=50"]);
        ChosenIn(component, "category").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("?kind=Deed")]
    [InlineData("?kind=deed")]
    public void Render_AKnownKind_IsChosenInTheForm(string query)
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open(query);

        // Assert
        ChosenIn(component, "kind").ShouldBe(["Deed"]);
        OptionsOf(component, "kind").ShouldBe(["Quest: Zadania", "Deed: Czyny"]);
    }

    [Fact]
    public void Render_WhenOnlyTheCategoriesFail_ShowsTheListOfTheChosenCategory()
    {
        // Arrange
        FailTheCategories();
        StubEntries(Entry("The Bird and Baby"));

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?category=Shire");

        // Assert
        _askedForEntries.ShouldBe([$"{EntriesHref}?kind=Quest&category=Shire&page=1&pageSize=50"]);
        component.Find("tbody td").TextContent.ShouldBe("The Bird and Baby");
        component.Find(".status-warning").TextContent.Trim().ShouldBe("Nie udało się wczytać kategorii.");
        ChosenIn(component, "category").ShouldBe(["Shire"]);
        OptionsOf(component, "category").ShouldBe([": Wszystkie", "Shire: Shire"]);
    }

    [Fact]
    public void Render_WhileTheCategoriesDoNotAnswer_ShowsTheListAndThenAsksForNoOther()
    {
        // Arrange
        TaskCompletionSource<ApiResult<CollectionResponse<string>>> pendingCategories = LeaveTheCategoriesPending();
        StubEntries(Entry("The Bird and Baby"));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();
        string firstCell = component.Find("tbody td").TextContent;
        pendingCategories.SetResult(ApiResult.Success(new CollectionResponse<string> { Items = ["Shire"] }));
        component.WaitForAssertion(() => OptionsOf(component, "category").ShouldBe([": Wszystkie", "Shire: Shire"]));

        // Assert
        firstCell.ShouldBe("The Bird and Baby");
        component.Find("tbody td").TextContent.ShouldBe("The Bird and Baby");
        _askedForEntries.ShouldHaveSingleItem();
    }

    [Fact]
    public void Render_WhenTheCategoriesFailAfterTheListCame_WarnsAndKeepsTheList()
    {
        // Arrange: with no category in the address the list does not wait, so the warning comes later than the list.
        TaskCompletionSource<ApiResult<CollectionResponse<string>>> pendingCategories = LeaveTheCategoriesPending();
        StubEntries(Entry("The Bird and Baby"));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();
        string firstCell = component.Find("tbody td").TextContent;
        pendingCategories.SetResult(ApiResult.Failure<CollectionResponse<string>>(new ProblemDetails()));

        // Assert
        component.WaitForAssertion(() =>
            component.Find(".status-warning").TextContent.Trim().ShouldBe("Nie udało się wczytać kategorii."));
        firstCell.ShouldBe("The Bird and Baby");
        component.Find("tbody td").TextContent.ShouldBe("The Bird and Baby");
    }

    [Fact]
    public void Render_WithACategoryWhileTheCategoriesDoNotAnswer_WaitsWithTheList()
    {
        // Arrange: nobody knows yet whether the chosen kind has this category.
        LeaveTheCategoriesPending();
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?category=Shire");

        // Assert
        _askedForEntries.ShouldBeEmpty();
        component.Find(".loading-indicator").TextContent.Trim().ShouldBe("Wczytywanie katalogu…");
    }

    /// <summary>The field is drawn again when its options come, and that would undo a change made before (#369).</summary>
    [Theory]
    [InlineData("", ": Wszystkie")]
    [InlineData("?category=Shire", "Shire: Shire")]
    public void Render_WhileTheCategoriesDoNotAnswer_TheirFieldOffersOnlyWhatIsChosen(string query, string onlyOption)
    {
        // Arrange
        LeaveTheCategoriesPending();
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open(query);

        // Assert
        OptionsOf(component, "category").ShouldBe([onlyOption]);
    }

    [Fact]
    public void Render_WhenEverythingLoads_ShowsNoWarning()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll(".status-warning, .error-message, .loading-indicator").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheListFails_ShowsOneErrorAndNoTable()
    {
        // Arrange
        FailTheCategories();
        _client
            .GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<PaginationResponse<CatalogEntryListItemResponse>>(new ProblemDetails()));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".error-message[role=alert]").TextContent.ShouldContain("Nie udało się wczytać katalogu.");
        component.FindAll("table, .empty, .status-warning").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("", 0, "Brak danych", "Katalog nie ma jeszcze danych dla rodzaju „Zadania”. Pojawią się tutaj, gdy administrator je wczyta.")]
    [InlineData("?kind=deed&sort=name", 0, "Brak danych", "Katalog nie ma jeszcze danych dla rodzaju „Czyny”. Pojawią się tutaj, gdy administrator je wczyta.")]
    [InlineData("?category=Shire", 0, "Brak danych", "Katalog nie ma jeszcze danych dla rodzaju „Zadania”. Pojawią się tutaj, gdy administrator je wczyta.")]
    [InlineData("?kind=Item", 0, "Brak danych", "Katalog nie ma danych dla rodzaju „Item”.")]
    [InlineData("?search=zzz", 0, "Brak wyników", "Żaden wpis nie pasuje do wybranych filtrów.")]
    [InlineData("?progress=Complete", 0, "Brak wyników", "Żaden wpis nie pasuje do wybranych filtrów.")]
    [InlineData("?page=9", 60, "Brak wyników", "Ta lista nie ma tylu stron. Wróć do pierwszej albo ostatniej strony.")]
    [InlineData("?page=9&search=axe", 60, "Brak wyników", "Ta lista nie ma tylu stron. Wróć do pierwszej albo ostatniej strony.")]
    public void Render_AnEmptyList_SaysWhy(string query, int totalCount, string heading, string text)
    {
        // Arrange
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse> { Items = [], Page = 1, PageSize = 50, TotalCount = totalCount });

        // Act
        IRenderedComponent<CatalogComponent> component = Open(query);

        // Assert
        component.Find(".empty h2").TextContent.ShouldBe(heading);
        component.Find(".empty p").TextContent.ShouldBe(text);
        component.FindAll("table").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AnUnknownKind_StaysChosenInTheForm()
    {
        // Arrange
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse> { Items = [], Page = 1, PageSize = 50, TotalCount = 0 });

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?kind=Item");

        // Assert
        OptionsOf(component, "kind").ShouldBe(["Quest: Zadania", "Deed: Czyny", "Item: Item"]);
        ChosenIn(component, "kind").ShouldBe(["Item"]);
    }

    [Fact]
    public void Render_ThePager_FollowsTheServersLinksAndKeepsTheFilters()
    {
        // Arrange
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse>
        {
            Items = [Entry()],
            Page = 2,
            PageSize = 25,
            TotalCount = 100,
            Links = [.. new[] { Rels.FirstPage, Rels.PreviousPage, Rels.NextPage, Rels.LastPage }.Select(rel => new LinkDto("/x", rel, "GET"))]
        });

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?search=axe&sort=name&page=2&pageSize=25");

        // Assert
        component.FindAll(".pager a").Select(link => link.GetAttribute("href")).ShouldBe(
        [
            "/catalog?search=axe&sort=name&pageSize=25",
            "/catalog?search=axe&sort=name&pageSize=25",
            "/catalog?search=axe&sort=name&page=3&pageSize=25",
            "/catalog?search=axe&sort=name&page=4&pageSize=25"
        ]);
        component.Find(".pager-status").TextContent.ShouldBe("2 / 4");
        component.FindAll(".results-meta .count").Select(count => count.TextContent).ShouldBe(["Znaleziono: 100", "Strona 2 z 4"]);
    }

    [Theory]
    [InlineData(Rels.NextPage, "Następna →")]
    [InlineData(Rels.PreviousPage, "← Poprzednia")]
    [InlineData(Rels.FirstPage, "« Pierwsza")]
    [InlineData(Rels.LastPage, "Ostatnia »")]
    public void Render_ThePagerWithOneLink_TurnsTheOthersOff(string rel, string onlyLink)
    {
        // Arrange
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse>
        {
            Items = [Entry()], Page = 2, PageSize = 50, TotalCount = 150, Links = [new LinkDto("/x", rel, "GET")]
        });

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?page=2");

        // Assert
        component.FindAll(".pager a").ShouldHaveSingleItem().TextContent.ShouldBe(onlyLink);
        component.FindAll(".pager .is-disabled").Count.ShouldBe(3);
    }

    [Fact]
    public void Render_AListOfOnePage_ShowsNoPager()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll(".pager").ShouldBeEmpty();
    }

    [Fact]
    public void Render_TheForm_SendsEachFieldUnderItsOwnOptionName()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find("form[method=get]").QuerySelectorAll("input, select")
            .Select(field => (field.Id, field.GetAttribute("name")))
            .ShouldBe(
            [
                ("search", "search"), ("kind", "kind"), ("category", "category"), ("progress", "progress"),
                ("pageSize", "pageSize")
            ]);
    }

    [Fact]
    public void Render_TheClearLink_DropsEveryOption()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component =
            Open("?kind=Deed&search=axe&progress=Complete&sort=name&page=2&pageSize=25");

        // Assert
        IElement clear = component.FindAll("form[method=get] a").ShouldHaveSingleItem();
        clear.TextContent.ShouldBe("Wyczyść");
        clear.GetAttribute("href").ShouldBe("/catalog");
    }

    [Fact]
    public void Render_WhileTheListIsStillLoading_ShowsTheLoadingLine()
    {
        // Arrange: the page renders once before the list arrives.
        TaskCompletionSource<ApiResult<PaginationResponse<CatalogEntryListItemResponse>>> pendingLoad = new();
        _client
            .GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(pendingLoad.Task);

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".loading-indicator").TextContent.Trim().ShouldBe("Wczytywanie katalogu…");
        component.FindAll("table, .empty, .error-message, .results-meta").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheListFailsWithAKnownStatus_ShowsItsReason()
    {
        // Arrange
        _client
            .GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<PaginationResponse<CatalogEntryListItemResponse>>(new ProblemDetails { Status = 429 }));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".error-message .problem-headline").TextContent
            .ShouldBe("Zbyt wiele żądań. Odczekaj chwilę i spróbuj ponownie.");
    }

    [Fact]
    public void Render_AListWithNoEntries_ShowsTheCountAndNoPageNumber()
    {
        // Arrange
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse> { Items = [], Page = 1, PageSize = 50, TotalCount = 0 });

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll(".results-meta .count").ShouldHaveSingleItem().TextContent.ShouldBe("Znaleziono: 0");
    }

    [Fact]
    public void Render_ThePagerPastTheSecondPage_GoesBackOnePageOnly()
    {
        // Arrange
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse>
        {
            Items = [Entry()],
            Page = 4,
            PageSize = 50,
            TotalCount = 300,
            Links = [new LinkDto("/x", Rels.PreviousPage, "GET")]
        });

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?page=4");

        // Assert
        component.Find(".pager a[rel=prev]").GetAttribute("href").ShouldBe("/catalog?page=3");
    }

    [Theory]
    [InlineData("", "?kind=Quest")]
    [InlineData("?kind=deed", "?kind=Deed")]
    [InlineData("?kind=Item", "?kind=Item")]
    public void Render_TheCategories_AreOfTheChosenKind(string query, string expectedOptions)
    {
        // Arrange
        StubEntries(Entry());

        // Act
        Open(query);

        // Assert
        _askedForCategories.ShouldBe([$"{CategoriesHref}{expectedOptions}"]);
    }

    [Fact]
    public void Render_WithEveryOption_AsksTheApiForEachOne()
    {
        // Arrange
        StubCategories("Lore");
        StubEntries(Entry());

        // Act
        Open("?kind=Deed&category=Lore&search=axe&progress=InProgress&sort=name:desc&page=3&pageSize=25");

        // Assert
        _askedForEntries.ShouldBe(
            [$"{EntriesHref}?kind=Deed&category=Lore&search=axe&progress=InProgress&sort=name%3Adesc&page=3&pageSize=25"]);
    }

    /// <summary>
    /// The query itself is tested apart. Here the values pass through Blazor's own binding, which fails the page
    /// on a number it cannot read (#1356).
    /// </summary>
    [Theory]
    [InlineData("?page=abc")]
    [InlineData("?page=1.5")]
    [InlineData("?page=99999999999")]
    [InlineData("?pageSize=abc")]
    [InlineData("?progress=7&sort=did:desc&page=-3&pageSize=1000")]
    public void Render_WithValuesThePageCannotRead_ShowsTheDefaultList(string query)
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open(query);

        // Assert
        _askedForEntries.ShouldBe([$"{EntriesHref}?kind=Quest&page=1&pageSize=50"]);
        component.FindAll("tbody tr").ShouldHaveSingleItem();
    }

    public CatalogTests()
    {
        StubCategories();
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries, Rels.CatalogCategories));
        Services.AddScoped<CatalogLoader>();
    }

    private static CatalogEntryListItemResponse Entry(
        string name = "The Bird and Baby",
        string? category = "Shire",
        int? level = 7,
        CatalogEntryProgressResponse? progress = null) =>
        new(1879048439, "Quest", name, category, level, progress ?? new CatalogEntryProgressResponse(1, 0, 0, 0, 1, 0));

    private static string[] OptionsOf(IRenderedComponent<CatalogComponent> component, string selectId) =>
        [.. component.FindAll($"#{selectId} option").Cast<IHtmlOptionElement>().Select(option => $"{option.Value}: {option.TextContent.Trim()}")];

    private static string?[] ChosenIn(IRenderedComponent<CatalogComponent> component, string selectId) =>
        [.. component.FindAll($"#{selectId} option[selected]").Select(option => option.GetAttribute("value"))];

    private IRenderedComponent<CatalogComponent> Open(string query = "")
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"/catalog{query}");
        return Render<CatalogComponent>();
    }

    private void StubEntries(CatalogEntryListItemResponse entry) =>
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse> { Items = [entry], Page = 1, PageSize = 50, TotalCount = 1 });

    private void StubEntries(PaginationResponse<CatalogEntryListItemResponse> page) =>
        _client
            .GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(
                Arg.Do<string>(_askedForEntries.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(page));

    private void StubCategories(params string[] categories) =>
        _client
            .GetApiResultAsync<CollectionResponse<string>>(
                Arg.Do<string>(_askedForCategories.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new CollectionResponse<string> { Items = categories }));

    private TaskCompletionSource<ApiResult<CollectionResponse<string>>> LeaveTheCategoriesPending()
    {
        TaskCompletionSource<ApiResult<CollectionResponse<string>>> pending = new();
        _client
            .GetApiResultAsync<CollectionResponse<string>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);

        return pending;
    }

    private void FailTheCategories() =>
        _client
            .GetApiResultAsync<CollectionResponse<string>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<CollectionResponse<string>>(new ProblemDetails()));
}

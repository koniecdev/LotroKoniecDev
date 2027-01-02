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
/// The list over a stubbed API: the filters, the empty lists and the failed loads. The start page is in
/// <see cref="CatalogStartTests"/>, the addresses in <see cref="CatalogListQueryTests"/>, and the real answers in the
/// browser flow.
/// </summary>
public sealed class CatalogTests : BunitContext
{
    private static readonly string EntriesHref = StubDiscoveryCache.HrefFor(Rels.CatalogEntries);

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();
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
    public void Render_TheForm_OffersTheKindsAndTheProgress()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?category=Shire&progress=InProgress&pageSize=25&search=bird");

        // Assert
        OptionsOf(component, "kind").ShouldBe(["Quest: Zadania", "Deed: Czyny", "Item: Przedmioty"]);
        OptionsOf(component, "progress").ShouldBe(
        [
            ": Wszystkie", "Untouched: Nic nie zatwierdzono", "InProgress: Częściowo zatwierdzone",
            "Complete: Wszystko zatwierdzone"
        ]);
        ChosenIn(component, "kind").ShouldBe(["Quest"]);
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
            ["/catalog?kind=Quest&sort=name", "/catalog?kind=Quest", "/catalog?kind=Quest&sort=level", "/catalog?kind=Quest&sort=progress"]);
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
        OptionsOf(component, "kind").ShouldBe(["Quest: Zadania", "Deed: Czyny", "Item: Przedmioty"]);
    }

    [Fact]
    public void Render_WhenTheListLoads_ShowsNoErrorAndNoLoadingLine()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.FindAll(".error-message, .loading-indicator").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheListFails_ShowsOneErrorAndNoTable()
    {
        // Arrange
        _client
            .GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<PaginationResponse<CatalogEntryListItemResponse>>(new ProblemDetails()));

        // Act
        IRenderedComponent<CatalogComponent> component = Open();

        // Assert
        component.Find(".error-message[role=alert]").TextContent.ShouldContain("Nie udało się wczytać katalogu.");
        component.FindAll("table, .empty").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("?kind=Quest", 0, "Brak danych", "Katalog nie ma jeszcze danych dla rodzaju „Zadania”. Pojawią się tutaj, gdy administrator je wczyta.")]
    [InlineData("?kind=deed&sort=name", 0, "Brak danych", "Katalog nie ma jeszcze danych dla rodzaju „Czyny”. Pojawią się tutaj, gdy administrator je wczyta.")]
    [InlineData("?category=Shire", 0, "Brak wyników", "Żaden wpis nie pasuje do wybranych filtrów.")]
    [InlineData("?kind=Deed&zone=Yondershire", 0, "Brak wyników", "Żaden wpis nie pasuje do wybranych filtrów.")]
    [InlineData("?kind=Item", 0, "Brak danych", "Katalog nie ma jeszcze danych dla rodzaju „Przedmioty”. Pojawią się tutaj, gdy administrator je wczyta.")]
    [InlineData("?kind=NewerKind", 0, "Brak danych", "Katalog nie ma danych dla rodzaju „NewerKind”.")]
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
        IRenderedComponent<CatalogComponent> component = Open("?kind=NewerKind");

        // Assert
        OptionsOf(component, "kind").ShouldBe(["Quest: Zadania", "Deed: Czyny", "Item: Przedmioty", "NewerKind: NewerKind"]);
        ChosenIn(component, "kind").ShouldBe(["NewerKind"]);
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
        IRenderedComponent<CatalogComponent> component = Open("?zone=Shire&search=axe&sort=name&page=2&pageSize=25");

        // Assert
        component.FindAll(".pager a").Select(link => link.GetAttribute("href")).ShouldBe(
        [
            "/catalog?kind=Quest&zone=Shire&search=axe&sort=name&pageSize=25",
            "/catalog?kind=Quest&zone=Shire&search=axe&sort=name&pageSize=25",
            "/catalog?kind=Quest&zone=Shire&search=axe&sort=name&page=3&pageSize=25",
            "/catalog?kind=Quest&zone=Shire&search=axe&sort=name&page=4&pageSize=25"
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
                ("search", "search"), ("kind", "kind"), ("progress", "progress"), ("pageSize", "pageSize")
            ]);
    }

    [Theory]
    [InlineData("?kind=Deed&zone=Shire", "Shire", new[] { "zone: Shire" })]
    [InlineData("?category=Mission", "Mission", new[] { "category: Mission" })]
    [InlineData("?category=Moria: Durin's Way&zone=Moria", "Moria: Durin's Way", new[] { "category: Moria: Durin's Way", "zone: Moria" })]
    [InlineData("?kind=Quest", "Wszystkie", new string[0])]
    public void Render_TheChosenName_StandsInTheFormWithALinkToTheStartPage(string query, string name, string[] hiddenFields)
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component = Open(query);

        // Assert: the form sends it along, so the other filters keep it.
        component.Find(".chosen-name").TextContent.ShouldBe($"{name} · zmień");
        component.Find(".chosen-name a").GetAttribute("href").ShouldBe("/catalog");
        component.FindAll("form[method=get] input[type=hidden]")
            .Select(field => $"{field.GetAttribute("name")}: {field.GetAttribute("value")}").ShouldBe(hiddenFields);
    }

    [Fact]
    public void Render_TheWholeListOfItems_OffersNoOtherNameButLinksEveryCategory()
    {
        // Arrange: class 0 of the items is no category.
        StubEntries(Entry("Iron Helm", "Armour: Head") with { Kind = "Item" }, Entry("Lever", category: null) with { Kind = "Item" });

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?kind=Item");

        // Assert
        component.Find(".chosen-name").TextContent.ShouldBe("Wszystkie");
        component.FindAll(".chosen-name a").ShouldBeEmpty();
        component.FindAll("tbody tr").Select(row => row.Children[1].TextContent.Trim()).ShouldBe(["Armour: Head", "—"]);
        component.FindAll("tbody tr td:nth-child(2) a").ShouldHaveSingleItem()
            .GetAttribute("href").ShouldBe("/catalog?kind=Item&category=Armour%3A%20Head");
    }

    [Fact]
    public void Render_TheItemsOfOneCategory_LeadsBackToTheWholeListOfItems()
    {
        // Arrange
        StubEntries(Entry("Iron Helm", "Armour: Head") with { Kind = "Item" });

        // Act
        IRenderedComponent<CatalogComponent> component = Open("?kind=Item&category=Armour: Head");

        // Assert
        component.Find(".chosen-name").TextContent.ShouldBe("Armour: Head · zmień");
        component.Find(".chosen-name a").GetAttribute("href").ShouldBe("/catalog?kind=Item");
        component.FindAll("tbody tr td:nth-child(2) a").ShouldBeEmpty();
    }

    [Fact]
    public void Render_TheClearLink_KeepsTheKindAndTheChosenName()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        IRenderedComponent<CatalogComponent> component =
            Open("?kind=Deed&zone=Shire&search=axe&progress=Complete&sort=name&page=2&pageSize=25");

        // Assert
        IElement clear = component.Find(".filter-actions a");
        clear.TextContent.ShouldBe("Wyczyść");
        clear.GetAttribute("href").ShouldBe("/catalog?kind=Deed&zone=Shire");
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
        component.Find(".pager a[rel=prev]").GetAttribute("href").ShouldBe("/catalog?kind=Quest&page=3");
    }

    [Fact]
    public void Render_WithEveryOption_AsksTheApiForEachOne()
    {
        // Arrange
        StubEntries(Entry());

        // Act
        Open("?kind=Deed&category=Lore&zone=Shire&search=axe&progress=InProgress&sort=name:desc&page=3&pageSize=25");

        // Assert
        _askedForEntries.ShouldBe(
            [$"{EntriesHref}?kind=Deed&category=Lore&zone=Shire&search=axe&progress=InProgress&sort=name%3Adesc&page=3&pageSize=25"]);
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
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries));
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

    private IRenderedComponent<CatalogComponent> Open(string query = "?kind=Quest")
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"/catalog{query}");
        return Render<CatalogComponent>();
    }

    private void StubEntries(params CatalogEntryListItemResponse[] entries) =>
        StubEntries(new PaginationResponse<CatalogEntryListItemResponse>
        {
            Items = entries, Page = 1, PageSize = 50, TotalCount = entries.Length
        });

    private void StubEntries(PaginationResponse<CatalogEntryListItemResponse> page) =>
        _client
            .GetApiResultAsync<PaginationResponse<CatalogEntryListItemResponse>>(
                Arg.Do<string>(_askedForEntries.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(page));
}

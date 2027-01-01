using System.Text.RegularExpressions;
using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Components.Pages.Dashboard;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using DashboardComponent = LotroKoniecDev.Frontend.Components.Pages.Dashboard.Dashboard;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Dashboard;

public sealed partial class DashboardTests : BunitContext
{
    private static readonly CatalogCategoryGroupResponse Zones = new(
        CatalogCategoryGroup.Zones,
        [
            new CatalogCategoryRowResponse("Angmar", CatalogLevelRange.UpTo50, 43, 50, [Numbers("Quest", 209, 12, 100), Numbers("Deed", 127, 0, 300)], []),
            new CatalogCategoryRowResponse("Nowhere", null, null, null, [Numbers("Quest", 2, 1, 2)], [])
        ]);

    private static readonly CatalogCategoryGroupResponse Story = new(
        CatalogCategoryGroup.Story,
        [new CatalogCategoryRowResponse("Vol. I, Book 9", null, null, null, [Numbers("Quest", 24, 1, 900)], [])]);

    private static readonly CatalogCategoryGroupResponse Factions = new(
        CatalogCategoryGroup.Factions,
        [new CatalogCategoryRowResponse("The Iron Garrison", null, null, null, [Numbers("Deed", 7, 0, 50)], [])]);

    /// <summary>A group that nobody counted yet.</summary>
    private static readonly CatalogCategoryGroupResponse Festivals = new(
        CatalogCategoryGroup.Festivals,
        [new CatalogCategoryRowResponse("Yule", null, null, null, [Numbers("Quest", 9, 0, 0)], [])]);

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    [Fact]
    public void Render_WithRowsThatHaveNothingToTranslate_ShowsThemOnTheirOwnLineOutsideTheProgressNumbers()
    {
        // Arrange
        _client
            .GetApiResultAsync<TranslationStatsResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new TranslationStatsResponse(
                Total: 200, Translated: 150, Approved: 80, Remaining: 120, NothingToTranslate: 57)));

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        IElement line = component.Find(".stats-grid + .progress-caption");
        line.TextContent.Trim().ShouldBe("Nie do tłumaczenia: 57");
        component.FindAll(".stat-tile .lbl").Select(label => label.TextContent)
            .ShouldBe(["Do tłumaczenia", "Przetłumaczone", "Zatwierdzone", "Pozostałe"]);
        component.FindAll(".stat-tile .num").Select(number => number.TextContent).ShouldBe(["200", "150", "80", "120"]);
        component.Find(".panel .progress-caption").TextContent.Trim().ShouldBe("40% zatwierdzone (80 z 200)");
    }

    [Fact]
    public void Render_WithACatalog_ShowsOneLinkPerLevelRangeAndPerGroup()
    {
        // Arrange
        StubStatistics();
        StubCatalog(Zones, Story, Factions, Festivals);

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        IElement section = component.FindAll(".panel").Last();
        section.QuerySelector("h2").ShouldNotBeNull().TextContent.ShouldBe("Postęp w katalogu");
        section.QuerySelectorAll("li > a").Select(row => (
                WhitespaceRegex().Replace(row.QuerySelector(".catalog-sum-name").ShouldNotBeNull().TextContent, " ").Trim(),
                row.QuerySelector(".catalog-sum-entries").ShouldNotBeNull().TextContent,
                row.QuerySelector("[role=progressbar]")?.GetAttribute("aria-valuenow"),
                row.QuerySelector(".progress-bar")?.GetAttribute("style"),
                row.QuerySelector(".catalog-percent")?.TextContent,
                row.GetAttribute("href")))
            .ShouldBe(
            [
                ("Poziom 1–50 · Eriador", "Zadania i czyny: 336", "3", "width: 3%", "3%", "/catalog#range-UpTo50"),
                ("Bez poziomu", "Zadania i czyny: 2", "50", "width: 50%", "50%", "/catalog#range-none"),
                ("Fabuła", "Zadania i czyny: 24", "1", "width: 1%", "1%", "/catalog#group-Story"),
                ("Frakcje", "Zadania i czyny: 7", "0", "width: 0%", "0%", "/catalog#group-Factions"),
                ("Festyny", "Zadania i czyny: 9", null, null, null, "/catalog#group-Festivals")
            ]);
    }

    [Fact]
    public void Render_WithACatalog_SaysInTheHeaderWhatThePercentCounts()
    {
        // Arrange
        StubStatistics();
        StubCatalog(Story);

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        component.FindAll(".panel").Last().QuerySelector(".panel-aside").ShouldNotBeNull().TextContent.ShouldBe("Zatwierdzone teksty");
    }

    /// <summary>Right after its start the API waits for its first count of the catalog.</summary>
    [Fact]
    public async Task Render_WhileTheCatalogLoads_AlreadyShowsTheNumbersAndNoSection()
    {
        // Arrange
        StubStatistics();
        TaskCompletionSource<ApiResult<CollectionResponse<CatalogCategoryGroupResponse>>> catalog = new();
        _client
            .GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(catalog.Task);

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();
        string[] numbersBefore = [.. component.FindAll(".stat-tile .num").Select(number => number.TextContent)];
        string?[] partsBefore = [.. component.FindAll(".content-wrap > *").Select(part => part.ClassName)];
        catalog.SetResult(ApiResult.Success(new CollectionResponse<CatalogCategoryGroupResponse> { Items = [Story] }));
        await component.WaitForElementAsync(".catalog-sum");

        // Assert
        numbersBefore.ShouldBe(["200", "150", "80", "120"]);
        partsBefore.ShouldBe(["stats-grid", "progress-caption", "panel"]);
        component.FindAll(".panel h2").Select(heading => heading.TextContent).ShouldBe(["Postęp zatwierdzania", "Postęp w katalogu"]);
    }

    [Fact]
    public void Render_WithAnEmptyCatalog_ShowsNoSection()
    {
        // Arrange
        StubStatistics();
        StubCatalog();

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        component.FindAll(".panel h2").Select(heading => heading.TextContent).ShouldBe(["Postęp zatwierdzania"]);
        component.FindAll("[role=status], [role=alert], .loading-indicator").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public void Render_WhenTheCatalogFails_KeepsTheNumbersAndSaysSoInOneSentence(int status)
    {
        // Arrange
        StubStatistics();
        _client
            .GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<CollectionResponse<CatalogCategoryGroupResponse>>(new ProblemDetails { Status = status }));

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        component.FindAll(".stat-tile .num").Select(number => number.TextContent).ShouldBe(["200", "150", "80", "120"]);
        IElement section = component.FindAll(".panel").Last();
        section.QuerySelector("h2").ShouldNotBeNull().TextContent.ShouldBe("Postęp w katalogu");
        section.QuerySelectorAll("[role=status]").ShouldHaveSingleItem().TextContent.Trim()
            .ShouldBe("Postęp w katalogu jest chwilowo niedostępny — odśwież stronę za chwilę.");
        section.QuerySelectorAll("a, .panel-aside").ShouldBeEmpty();
        component.FindAll("[role=alert]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheStatisticsFail_ShowsOnlyTheirError()
    {
        // Arrange
        _client
            .GetApiResultAsync<TranslationStatsResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationStatsResponse>(new ProblemDetails { Status = 500 }));
        StubCatalog(Story);

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        component.FindAll("[role=alert]").ShouldHaveSingleItem().TextContent.ShouldContain("Wystąpił nieoczekiwany błąd serwera.");
        component.FindAll(".panel").ShouldBeEmpty();
    }

    /// <summary>The API offers neither link to an account that is no translator.</summary>
    [Fact]
    public void Render_WithoutTheLinksOfATranslator_ShowsOnlyTheOneError()
    {
        // Arrange
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet());
        StubStatistics();
        StubCatalog(Story);

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        component.FindAll("[role=alert]").ShouldHaveSingleItem().TextContent.ShouldContain("Ta funkcja jest niedostępna");
        component.FindAll(".panel").ShouldBeEmpty();
    }

    [Fact]
    public void Render_TheLinkOfEveryRow_LeadsToAPlaceOnTheStartPageOfTheCatalog()
    {
        // Arrange
        StubStatistics();
        StubCatalog(Zones, Story, Festivals);

        // Act
        string[] addresses = [.. Render<DashboardComponent>().FindAll(".catalog-sum").Select(row => row.GetAttribute("href").ShouldNotBeNull())];
        IRenderedComponent<CatalogGroups> startPage = Render<CatalogGroups>();

        // Assert
        addresses.Select(address => address.Split('#')[0]).Distinct().ShouldBe(["/catalog"]);
        addresses.Select(address => startPage.Find($"[id='{address.Split('#')[1]}']"))
            .Select(place => (place.LocalName, place.QuerySelector("h2, h3").ShouldNotBeNull().TextContent.Split('·')[0].Trim()))
            .ShouldBe([("section", "Poziom 1–50"), ("section", "Bez poziomu"), ("details", "Fabuła"), ("details", "Festyny")]);
    }

    /// <summary>
    /// Without it Blazor changes the page in place and puts the focus on the heading, away from the place of the row.
    /// </summary>
    [Fact]
    public void Render_TheLinkOfEveryRow_LoadsTheWholePage()
    {
        // Arrange
        StubStatistics();
        StubCatalog(Zones, Story, Festivals);

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        component.FindAll(".catalog-sum").Select(row => row.Closest("[data-enhance-nav]")?.GetAttribute("data-enhance-nav"))
            .ShouldBe(["false", "false", "false", "false"]);
    }

    public DashboardTests()
    {
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.TranslationStats, Rels.CatalogCategories));
        Services.AddScoped<DashboardStatsLoader>();
        Services.AddScoped<CatalogLoader>();
        StubCatalog();
    }

    private static CatalogCategoryNumbersResponse Numbers(string kind, int entries, int approved, int totalSlots) =>
        new(kind, Category: null, entries, approved, totalSlots);

    private void StubStatistics() =>
        _client
            .GetApiResultAsync<TranslationStatsResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new TranslationStatsResponse(
                Total: 200, Translated: 150, Approved: 80, Remaining: 120, NothingToTranslate: 57)));

    private void StubCatalog(params CatalogCategoryGroupResponse[] groups) =>
        _client
            .GetApiResultAsync<CollectionResponse<CatalogCategoryGroupResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new CollectionResponse<CatalogCategoryGroupResponse> { Items = groups }));

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}

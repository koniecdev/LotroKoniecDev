using AngleSharp.Dom;
using Bunit.TestDoubles;
using LotroKoniecDev.Frontend.Components.Pages.Glossary;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Glossary;

public sealed class GlossaryHistoryTests : BunitContext
{
    private const string HistoryHref = "/advertised/glossary-history";

    private static readonly DateTimeOffset ChangedAt = new(2026, 7, 24, 21, 48, 0, TimeSpan.Zero);

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    [Fact]
    public void Render_AChange_ShowsWhoWhenAndTheTextBeforeAndAfter()
    {
        // Arrange
        StubChanges([], Change(
            GlossaryChangeKind.Changed,
            new GlossaryEntryTextResponse("Bounder", "Strażnik", "zawód", [], WarnsWhenMissing: true),
            new GlossaryEntryTextResponse("Bounder", "Pogranicznik", null, ["Pograniczniczka"], WarnsWhenMissing: false)));

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert: 21:48 UTC on a summer day is 23:48 in Poland (#736).
        IElement[] cells = [.. component.Find("[data-testid=glossary-change]").QuerySelectorAll("td")];
        cells[0].TextContent.ShouldBe("2026-07-24 23:48 czasu polskiego");
        cells[1].TextContent.Trim().ShouldBe("Bilbo");
        cells[2].TextContent.ShouldBe("Zmieniono");
        cells[3].TextContent.ShouldContain("Bounder → Strażnik");
        cells[3].TextContent.ShouldContain("zawód");
        cells[3].TextContent.ShouldNotContain("Bez ostrzeżenia");
        cells[4].TextContent.ShouldContain("Bounder → Pogranicznik");
        cells[4].TextContent.ShouldContain("Też: Pograniczniczka");
        cells[4].TextContent.ShouldContain("Bez ostrzeżenia");
    }

    [Theory]
    [InlineData(GlossaryChangeKind.Created, "Dodano", 3)]
    [InlineData(GlossaryChangeKind.Removed, "Usunięto", 4)]
    public void Render_ANewOrARemovedTerm_LeavesTheMissingSideEmpty(GlossaryChangeKind kind, string label, int emptyCell)
    {
        // Arrange
        GlossaryEntryTextResponse text = new("Shirriff", "Szeryf", null, [], WarnsWhenMissing: true);
        StubChanges([], Change(
            kind, kind is GlossaryChangeKind.Removed ? text : null, kind is GlossaryChangeKind.Created ? text : null));

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        IElement[] cells = [.. component.Find("[data-testid=glossary-change]").QuerySelectorAll("td")];
        cells[2].TextContent.ShouldBe(label);
        cells[emptyCell].TextContent.Trim().ShouldBe("—");
    }

    [Fact]
    public async Task Render_ForOneTerm_AsksOnlyForItsChangesAndOffersTheWholeHistory()
    {
        // Arrange
        Guid entry = Guid.NewGuid();
        StubChanges([Rels.NextPage], Change(GlossaryChangeKind.Created, null, null));
        ((BunitNavigationManager)Services.GetRequiredService<NavigationManager>())
            .NavigateTo($"/glossary/history?entry={entry}");

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        await _client.Received(1).GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(
            $"{HistoryHref}?entryId={entry}&page=1&pageSize=50", Arg.Any<CancellationToken>());
        component.FindAll(".head-actions a").Select(link => link.GetAttribute("href"))
            .ShouldBe(["/glossary/history", "/glossary"]);
        component.Find("nav.pager a").GetAttribute("href").ShouldBe($"/glossary/history?entry={entry}&page=2");
    }

    [Fact]
    public async Task Render_WithAnEntryThatCannotBeRead_ShowsTheWholeHistory()
    {
        // Arrange
        StubChanges([], Change(GlossaryChangeKind.Created, null, null));
        ((BunitNavigationManager)Services.GetRequiredService<NavigationManager>())
            .NavigateTo("/glossary/history?entry=zzz&page=abc");

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        await _client.Received(1).GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(
            $"{HistoryHref}?page=1&pageSize=50", Arg.Any<CancellationToken>());
        component.FindAll(".head-actions a").ShouldHaveSingleItem().GetAttribute("href").ShouldBe("/glossary");
    }

    [Fact]
    public void Render_WithNoChanges_ShowsTheEmptyState()
    {
        // Arrange
        StubChanges([]);

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        component.Find(".empty").TextContent.ShouldContain("Brak zmian");
        component.FindAll("table").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheHistoryCannotBeLoaded_ShowsTheError()
    {
        // Arrange
        StubChanges([]);
        _client.GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<PaginationResponse<GlossaryChangeResponse>>(new() { Status = 503 }));

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        component.Find(".error-message").TextContent.ShouldContain("Usługa jest chwilowo niedostępna.");
        component.FindAll("table, .empty").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("", "Każda zmiana terminu, od najnowszej. Są tu też terminy usunięte.")]
    [InlineData("?entry=3f2504e0-4f89-41d3-9a0c-0305e82c3301", "Zmiany jednego terminu, od najnowszej.")]
    public void Render_TheLede_SaysWhoseChangesTheListHolds(string query, string expected)
    {
        // Arrange
        StubChanges([]);
        ((BunitNavigationManager)Services.GetRequiredService<NavigationManager>()).NavigateTo($"/glossary/history{query}");

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        component.Find(".page-head .lede").TextContent.Trim().ShouldBe(expected);
    }

    [Fact]
    public void Render_WhileTheHistoryIsStillLoading_ShowsTheLoadingLine()
    {
        // Arrange: the page renders once before the history arrives.
        TaskCompletionSource<ApiResult<PaginationResponse<GlossaryChangeResponse>>> pendingLoad = new();
        StubChanges([]);
        _client.GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(pendingLoad.Task);

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        component.Find(".loading-indicator").TextContent.ShouldContain("Wczytywanie historii…");
        component.FindAll("table, .empty, .error-message").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ATextWithNoNoteAndNoOtherForms_ShowsOnlyTheTerms()
    {
        // Arrange
        StubChanges([], Change(
            GlossaryChangeKind.Created, null, new GlossaryEntryTextResponse("Shirriff", "Szeryf", null, [], WarnsWhenMissing: true)));

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        IElement after = component.Find("[data-testid=glossary-change]").QuerySelectorAll("td")[4];
        after.TextContent.Trim().ShouldBe("Shirriff → Szeryf");
        after.QuerySelectorAll(".glossary-note, .glossary-forms").ShouldBeEmpty();
    }

    [Fact]
    public async Task Render_WithAPage_AsksTheApiForIt()
    {
        // Arrange
        StubChanges([], Change(GlossaryChangeKind.Created, null, null));
        ((BunitNavigationManager)Services.GetRequiredService<NavigationManager>()).NavigateTo("/glossary/history?page=3");

        // Act
        Render<GlossaryHistory>();

        // Assert: only the call shows what the API was asked for.
        await _client.Received(1).GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(
            $"{HistoryHref}?page=3&pageSize=50", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Render_WhenTheServerOffersNoOtherPage_DrawsNoPager()
    {
        // Arrange
        StubChanges([], Change(GlossaryChangeKind.Created, null, null));

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        component.FindAll("nav.pager").ShouldBeEmpty();
    }

    [Fact]
    public void Render_OnTheLastPageOfTheWholeHistory_LinksOnlyToThePageBefore()
    {
        // Arrange
        StubChanges([]);
        _client.GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new PaginationResponse<GlossaryChangeResponse>
            {
                Items = [Change(GlossaryChangeKind.Created, null, null)],
                Page = 3,
                PageSize = 50,
                TotalCount = 101,
                Links = [new LinkDto("/advertised/previous-page", Rels.PreviousPage, "GET")]
            }));

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        IElement link = component.FindAll("nav.pager a").ShouldHaveSingleItem();
        (link.TextContent, link.GetAttribute("href")).ShouldBe(("← Poprzednia", "/glossary/history?page=2"));
        component.Find("nav.pager span.is-disabled").TextContent.ShouldBe("Następna →");
    }

    [Fact]
    public void Render_TheAuthor_KeepsTheWholeNameInItsTooltip()
    {
        // Arrange: the column cuts a long name (#1544).
        StubChanges([], Change(GlossaryChangeKind.Created, null, null));

        // Act
        IRenderedComponent<GlossaryHistory> component = Render<GlossaryHistory>();

        // Assert
        component.Find("[data-testid=glossary-change] .author-name").GetAttribute("title").ShouldBe("Bilbo");
    }

    public GlossaryHistoryTests()
    {
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.Glossary));
        Services.AddScoped<GlossaryLoader>();
        AddAuthorization().SetAuthorized("Frodo");
    }

    private void StubChanges(string[] rels, params GlossaryChangeResponse[] changes)
    {
        _client.GetApiResultAsync<PaginationResponse<GlossaryEntryResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new PaginationResponse<GlossaryEntryResponse>
            {
                Items = [],
                Page = 1,
                PageSize = 1,
                TotalCount = 0,
                Links = [new LinkDto(HistoryHref, Rels.History, "GET")]
            }));
        _client.GetApiResultAsync<PaginationResponse<GlossaryChangeResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new PaginationResponse<GlossaryChangeResponse>
            {
                Items = changes,
                Page = 1,
                PageSize = 50,
                TotalCount = changes.Length,
                Links = [.. rels.Select(rel => new LinkDto($"/advertised/{rel}", rel, "GET"))]
            }));
    }

    private static GlossaryChangeResponse Change(
        GlossaryChangeKind kind, GlossaryEntryTextResponse? before, GlossaryEntryTextResponse? after) =>
        new(
            GlossaryChangeId.Create(),
            GlossaryEntryId.Create(),
            kind,
            new TranslatorSummaryResponse(TranslatorId.Create(), "Bilbo"),
            ChangedAt,
            before,
            after);
}

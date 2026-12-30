using AngleSharp.Dom;
using Bunit.TestDoubles;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using EditorComponent = LotroKoniecDev.Frontend.Components.Pages.Editor.Editor;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

/// <summary>When the editor shows a row's history, which page of it, and what it says when it cannot (#50).</summary>
public sealed class EditorHistoryTests : BunitContext
{
    private const string HistoryHref = "https://tms.example/hateoas/translations/abc/history";
    private const string ApproveHref = "https://tms.example/hateoas/translations/abc/approve";
    private static readonly DateTimeOffset RowUpdatedAt = new(2026, 12, 20, 12, 30, 15, 123, 456, TimeSpan.Zero);
    private static readonly Guid RowId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5d1");

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    [Fact]
    public void Render_ARowWithAHistory_ShowsItUnderTheEditor()
    {
        StubRow();
        StubHistory(HistoryOf(Entry("Stary")));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find("section.translation-history li .editor-source").TextContent.ShouldBe("Stary");
        component.FindAll("textarea#translated").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_AHistoryWithARestore_PutsTheButtonsInAFormWithTheTimeThePageShows()
    {
        StubRow();
        StubHistory(HistoryOf(Entry("Stary", approvable: true)));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement form = component.Find("section.translation-history").Closest("form").ShouldNotBeNull();
        form.QuerySelector("input[name=RestoreUpdatedAtField]")!.GetAttribute("value").ShouldBe("2026-12-20T12:30:15.1234560+00:00");
        form.QuerySelector("button")!.GetAttribute("name").ShouldBe("RestoreProposalIdField");
    }

    [Theory]
    [InlineData(TranslationStatus.Approved, 0)]
    [InlineData(TranslationStatus.NeedsReview, 1)]
    public void Render_TheVersionWhoseCopyIsLive_OffersItsRestoreOnlyWhileTheCopyIsOutOfTheGame(
        TranslationStatus status, int buttons)
    {
        // Right after a restore the version is in the game, so its button could change nothing.
        TranslationHistoryEntryResponse older = Entry("Stary", approvable: true);
        StubRow(status: status, liveText: "Stary", liveCopies: older.Proposal!.Id);
        StubHistory(HistoryOf(older));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".translation-history button").Count.ShouldBe(buttons);
        component.FindAll("input[name=RestoreUpdatedAtField]").Count.ShouldBe(buttons);
    }

    [Fact]
    public void Render_AHistoryWithNoRestore_DrawsNoRestoreForm()
    {
        StubRow();
        StubHistory(HistoryOf(Entry("Stary")));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find("section.translation-history").Closest("form").ShouldBeNull();
        component.FindAll("input[name=RestoreUpdatedAtField]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AHistoryWithNoRestoreWithoutAPost_LeavesNoHiddenRestoreForm()
    {
        // The hidden form is there only to receive a restore post that the fresh history no longer offers (#1488).
        StubRow();
        StubHistory(HistoryOf(Entry("Stary")));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("section.translation-history").Count.ShouldBe(1);
        component.FindAll("form[hidden]").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(TranslationStatus.Approved, true, "W grze", "Tekst w grze")]
    [InlineData(TranslationStatus.NeedsReview, true, "Poza grą", "Ostatni zatwierdzony tekst (poza grą)")]
    [InlineData(TranslationStatus.Approved, false, "Poza grą", "Ostatni zatwierdzony tekst (poza grą)")]
    public void Render_TheLiveText_IsCalledInTheGameOnlyOnAnApprovedRowTheGameStillHas(
        TranslationStatus status, bool offersSave, string label, string heading)
    {
        // A removed row keeps its status and loses its save link; its text is in no game file.
        StubRow(status: status, offersSave: offersSave, liveText: "Cześć.");
        StubHistory(HistoryOf(Entry("Cześć.", isLive: true)));
        IRenderedComponent<EditorComponent> withNothingWaiting = RenderEditor();
        StubRow(status: status, offersSave: offersSave, liveText: "Cześć.", waitingText: "Hej.");

        IRenderedComponent<EditorComponent> withAChangeWaiting = RenderEditor();

        withNothingWaiting.FindAll(".translation-history .badge").Select(badge => badge.TextContent.Trim())
            .ShouldBe(["Zatwierdzona", label]);
        withNothingWaiting.FindAll(".editor-grid .panel-aside").Select(aside => aside.TextContent).ShouldBe(["Oryginał", label]);
        withAChangeWaiting.Find(".editor-live h3").TextContent.ShouldBe(heading);
    }

    [Fact]
    public void Render_ARowNobodyTranslated_ShowsNoPanelAndNoNotice()
    {
        StubRow();
        StubHistory(new PaginationResponse<TranslationHistoryEntryResponse> { Items = [], Page = 1, PageSize = 20, TotalCount = 0 });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("section.translation-history").ShouldBeEmpty();
        component.FindAll(".history-unavailable").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheHistoryFailsToLoad_KeepsTheEditorAndShowsAShortNotice()
    {
        StubRow();
        _client
            .GetApiResultAsync<PaginationResponse<TranslationHistoryEntryResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<PaginationResponse<TranslationHistoryEntryResponse>>(new() { Title = "Błąd serwera." }));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".history-unavailable").TextContent.ShouldContain("Nie udało się wczytać historii tego wiersza.");
        component.FindAll("textarea#translated").Count.ShouldBe(1);
        component.FindAll("section.translation-history").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheRowLacksTheHistoryRel_NeverAsksForIt()
    {
        StubRow(hasHistory: false);

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("section.translation-history").ShouldBeEmpty();
        component.FindAll(".history-unavailable").ShouldBeEmpty();
        _client.DidNotReceive().GetApiResultAsync<PaginationResponse<TranslationHistoryEntryResponse>>(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("?historyPage=3", 3)]
    [InlineData("?historyPage=2147483647", 2147483647)]
    [InlineData("?historyPage=0", 1)]
    [InlineData("?historyPage=-2", 1)]
    [InlineData("?historyPage=2147483648", 1)]
    [InlineData("?historyPage=druga", 1)]
    [InlineData("?historyPage=", 1)]
    public void Render_AsksForThePageInTheAddress_OrForTheNewestEntries(string query, int page)
    {
        // Only the stubbed address answers, so a rendered panel proves which page the editor asked for.
        StubRow();
        StubHistory(HistoryOf(Entry("Stary")), page);
        Navigation().NavigateTo($"/editor/{RowId}{query}");

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("section.translation-history").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_ThePagerLinks_KeepTheListStateAndThePlaceOpenAtThePanelAndDropTheFlags()
    {
        StubRow();
        StubHistory(
            new PaginationResponse<TranslationHistoryEntryResponse>
            {
                Items = [Entry("Stary")],
                Page = 2,
                PageSize = 1,
                TotalCount = 3,
                Links =
                [
                    new LinkDto($"{HistoryHref}?page=1", Rels.PreviousPage, "GET"),
                    new LinkDto($"{HistoryHref}?page=3", Rels.NextPage, "GET")
                ]
            },
            page: 2);
        Navigation().NavigateTo($"/editor/{RowId}?page=4&search=Frodo&place=azoxOjI&restored=true&historyPage=2");

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find("nav.pager a[rel=prev]").GetAttribute("href")
            .ShouldBe($"/editor/{RowId}?page=4&search=Frodo&place=azoxOjI#historia");
        component.Find("nav.pager a[rel=next]").GetAttribute("href")
            .ShouldBe($"/editor/{RowId}?page=4&search=Frodo&place=azoxOjI&historyPage=3#historia");
        component.Find("section.translation-history").Id.ShouldBe("historia");
    }

    /// <summary>The page of the history and the page of the catalog list are two options of one address (#371).</summary>
    [Fact]
    public void Render_FromACatalogEntry_KeepsTheEntryAndTheCatalogListInThePageLinks()
    {
        StubRow();
        StubHistory(
            HistoryOf(Entry("Stary")) with { Links = [new LinkDto($"{HistoryHref}?page=2", Rels.NextPage, "GET")] });
        Navigation().NavigateTo($"/editor/{RowId}?entry=Quest/1879048439&category=Shire&page=4");

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find("nav.pager a[rel=next]").GetAttribute("href")
            .ShouldBe($"/editor/{RowId}?entry=Quest%2F1879048439&category=Shire&page=4&historyPage=2#historia");
    }

    [Fact]
    public void Render_AfterARestore_ShowsTheConfirmation()
    {
        StubRow();
        StubHistory(HistoryOf(Entry("Stary")));
        Navigation().NavigateTo($"/editor/{RowId}?restored=true");

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".status-message.status-success").TextContent.Trim()
            .ShouldBe("Starszą wersję przywrócono i dołączono do dystrybucji.");
    }

    [Fact]
    public void Render_WhenTheRowFailsToLoadAfterARestore_StillShowsTheConfirmationAboveTheLoadError()
    {
        // A good restore never ends without a sign (#1122).
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));
        Navigation().NavigateTo($"/editor/{RowId}?restored=true");

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".status-message.status-success").TextContent.Trim()
            .ShouldBe("Starszą wersję przywrócono i dołączono do dystrybucji.");
        component.FindAll(".error-message").Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("restored=yes")]
    [InlineData("restored=false")]
    public void Render_WithARestoredFlagThatIsNotTrue_ShowsTheEditorWithoutTheConfirmation(string flag)
    {
        StubRow();
        StubHistory(HistoryOf(Entry("Stary")));
        Navigation().NavigateTo($"/editor/{RowId}?{flag}");

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("textarea#translated").Count.ShouldBe(1);
        component.FindAll(".status-message").ShouldBeEmpty();
    }

    public EditorHistoryTests()
    {
        Services.AddAntiforgery();
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.Translations));
        Services.AddScoped<TranslationEditorLoader>();
        AddAuthorization().SetAuthorized("Frodo");
    }

    private static PaginationResponse<TranslationHistoryEntryResponse> HistoryOf(TranslationHistoryEntryResponse entry) =>
        new() { Items = [entry], Page = 1, PageSize = 20, TotalCount = 1 };

    private static TranslationHistoryEntryResponse Entry(string text, bool approvable = false, bool isLive = false) =>
        new(TranslationHistoryEntryKinds.Proposal, RowUpdatedAt, new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"))
        {
            Proposal = new TranslationHistoryProposalResponse(
                TranslationProposalId.Create(),
                text,
                TranslationProposalOrigin.Save,
                CopiedFromProposalId: null,
                CopiedFromCreatedAt: null,
                TranslationProposalOutcome.Approved,
                new TranslatorSummaryResponse(TranslatorId.Create(), "Gandalf"),
                RowUpdatedAt,
                isLive)
            {
                Links = approvable ? [new LinkDto(ApproveHref, Rels.Approve, "POST")] : []
            }
        };

    private BunitNavigationManager Navigation() =>
        (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<EditorComponent> RenderEditor() =>
        Render<EditorComponent>(parameters => parameters.Add(component => component.Id, RowId));

    private void StubHistory(PaginationResponse<TranslationHistoryEntryResponse> history, int page = 1) =>
        _client
            .GetApiResultAsync<PaginationResponse<TranslationHistoryEntryResponse>>(
                $"{HistoryHref}?page={page}&pageSize=20", Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(history));

    /// <summary>With <paramref name="copies"/> it is the copy a restore of that proposal made.</summary>
    private static TranslationProposalResponse? Proposal(
        string? text, TranslationProposalOutcome outcome, TranslationProposalId? copies = null) =>
        text is null
            ? null
            : new TranslationProposalResponse(
                TranslationProposalId.Create(),
                text,
                new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
                copies is null ? TranslationProposalOrigin.Save : TranslationProposalOrigin.OlderVersionPutBack,
                copies,
                outcome,
                RowUpdatedAt,
                DecidedBy: null,
                DecidedAt: null);

    private void StubRow(
        bool hasHistory = true,
        bool offersSave = true,
        TranslationStatus status = TranslationStatus.Approved,
        string? liveText = null,
        string? waitingText = null,
        TranslationProposalId? liveCopies = null)
    {
        List<LinkDto> links = [];
        if (offersSave)
        {
            links.Add(new LinkDto("https://tms.example/hateoas/upsert", Rels.Upsert, "PUT"));
        }

        if (hasHistory)
        {
            links.Add(new LinkDto(HistoryHref, Rels.History, "GET"));
        }

        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new TranslationDetailResponse(
                TranslationId.FromValue(RowId),
                FileId: 620756992,
                GossipId: 1002,
                SourceText: "Hello.",
                ArgsOrder: null,
                ArgsId: null,
                TranslatedText: "Cześć.",
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                status,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: RowUpdatedAt)
            {
                Links = links,
                LiveProposal = Proposal(liveText, TranslationProposalOutcome.Approved, liveCopies),
                WaitingProposal = Proposal(waitingText, TranslationProposalOutcome.Waiting)
            }));
    }
}

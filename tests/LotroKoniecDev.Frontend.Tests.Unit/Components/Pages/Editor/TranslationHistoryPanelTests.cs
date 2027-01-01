using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

/// <summary>What the editor's history panel says about each entry, and where its restore buttons are (#50).</summary>
public sealed class TranslationHistoryPanelTests : BunitContext
{
    private const string RestoreField = "RestoreProposalIdField";
    private const string ApproveHref = "https://tms.example/hateoas/translations/abc/approve";

    // 12:30 UTC in December is 13:30 in Poland.
    private static readonly DateTimeOffset SavedAt = new(2026, 12, 20, 12, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DecidedAt = new(2026, 12, 21, 23, 5, 0, TimeSpan.Zero);

    [Fact]
    public void Render_AnApprovedSave_ShowsTheTextItsAuthorItsPolishTimesAndWhoApprovedIt()
    {
        IElement entry = RenderEntry(Entry(Proposal("Masz <--DO_NOT_TOUCH!--> złota")));

        entry.QuerySelector(".history-time")!.TextContent.ShouldBe("2026-12-20 13:30 czasu polskiego");
        LinesOf(entry).ShouldBe(["Zapisane przez: Frodo", "Zatwierdzone przez: Gandalf, 2026-12-22 00:05 czasu polskiego"]);
        BadgesOf(entry).ShouldBe(["Zatwierdzona"]);
        entry.QuerySelector(".editor-source")!.TextContent.ShouldBe("Masz <--DO_NOT_TOUCH!--> złota");
        entry.QuerySelector(".editor-source .ph-token")!.TextContent.ShouldBe("<--DO_NOT_TOUCH!-->");
    }

    [Theory]
    [InlineData(TranslationProposalOutcome.Waiting, "Czeka na zatwierdzenie", null)]
    [InlineData(TranslationProposalOutcome.Rejected, "Odrzucona", "Odrzucone przez: Gandalf, 2026-12-22 00:05 czasu polskiego")]
    [InlineData(TranslationProposalOutcome.Replaced, "Zastąpiona", "Zastąpione nowszym zapisem, 2026-12-22 00:05 czasu polskiego")]
    [InlineData(TranslationProposalOutcome.Withdrawn, "Wycofana", "Wycofane, 2026-12-22 00:05 czasu polskiego")]
    public void Render_ANotApprovedSave_SaysWhatBecameOfIt(TranslationProposalOutcome outcome, string badge, string? decision)
    {
        TranslationHistoryProposalResponse proposal = Proposal("Tekst") with
        {
            Outcome = outcome,
            DecidedBy = outcome is TranslationProposalOutcome.Rejected ? Person("Gandalf") : null,
            DecidedAt = outcome is TranslationProposalOutcome.Waiting ? null : DecidedAt
        };

        IElement entry = RenderEntry(Entry(proposal));

        BadgesOf(entry).ShouldBe([badge]);
        LinesOf(entry).ShouldBe(decision is null ? ["Zapisane przez: Frodo"] : ["Zapisane przez: Frodo", decision]);
    }

    [Theory]
    [InlineData("Termin:\n„Elf wysokiego rodu”", "Powód: Termin:\n„Elf wysokiego rodu”")]
    [InlineData(null, null)]
    public void Render_ASentBackText_ShowsTheReason(string? reason, string? expected)
    {
        TranslationHistoryProposalResponse proposal = Proposal("Wysoki elf") with
        {
            Outcome = TranslationProposalOutcome.Rejected,
            RejectionReason = reason
        };

        IElement entry = RenderEntry(Entry(proposal));

        entry.QuerySelector(".rejection-reason")?.TextContent.ShouldBe(expected);
        (entry.QuerySelector(".rejection-reason") is null).ShouldBe(expected is null);
    }

    [Theory]
    [InlineData(TranslationProposalOrigin.OlderVersionPutBack, "Przywrócona starsza wersja z 2026-12-20 13:30 czasu polskiego", "Przywrócone przez: Gandalf")]
    [InlineData(TranslationProposalOrigin.ApprovedAgain, "Ponowne zatwierdzenie wersji z 2026-12-20 13:30 czasu polskiego po zmianie tekstu angielskiego", "Ponownie zatwierdzone przez: Gandalf")]
    public void Render_ACopyMadeByAnApproval_NamesTheVersionTheAuthorOfTheTextAndWhoActed(
        TranslationProposalOrigin origin, string originLine, string decisionLine)
    {
        // The author did nothing at the entry's time, so no line says that they saved it then.
        TranslationHistoryProposalResponse proposal = Proposal("Tekst") with { Origin = origin, CopiedFromCreatedAt = SavedAt };

        IElement entry = RenderEntry(Entry(proposal) with { CreatedAt = DecidedAt });

        entry.QuerySelector(".history-time")!.TextContent.ShouldBe("2026-12-22 00:05 czasu polskiego");
        LinesOf(entry).ShouldBe([originLine, "Autor tekstu: Frodo", decisionLine]);
    }

    [Theory]
    [InlineData(TranslationProposalOrigin.OlderVersionPutBack, "Przywrócona starsza wersja")]
    [InlineData(TranslationProposalOrigin.ApprovedAgain, "Ponowne zatwierdzenie wersji po zmianie tekstu angielskiego")]
    public void Render_ACopyOfATextWithNoExactTime_NamesNoTimeOfTheVersion(TranslationProposalOrigin origin, string originLine)
    {
        IElement entry = RenderEntry(Entry(Proposal("Tekst") with { Origin = origin, CopiedFromCreatedAt = null }));

        LinesOf(entry)[0].ShouldBe(originLine);
    }

    [Theory]
    [InlineData(TranslationProposalOrigin.IdenticalTextCopy, "Kopia z innego wiersza z tym samym tekstem angielskim")]
    [InlineData(TranslationProposalOrigin.PatternSave, "Zapis wzorem dla grupy tekstów")]
    [InlineData(TranslationProposalOrigin.AiDraft, "Szkic AI")]
    public void Render_ASaveThatIsNotAPlainOne_NamesItsOrigin(TranslationProposalOrigin origin, string originLine)
    {
        IElement entry = RenderEntry(Entry(Proposal("Tekst") with { Origin = origin }));

        LinesOf(entry)[0].ShouldBe(originLine);
        LinesOf(entry)[1].ShouldBe("Zapisane przez: Frodo");
    }

    [Fact]
    public void Render_ABackfilledTextThatWasApprovedBefore_MarksBothTimesAsApproximate()
    {
        // The backfill gave such a text the row's last change as both times (spec 0014).
        IElement entry = RenderEntry(
            Entry(Proposal("Tekst") with { Origin = TranslationProposalOrigin.Backfill, DecidedAt = SavedAt }));

        entry.QuerySelector(".history-time")!.TextContent.ShouldBe("około 2026-12-20 13:30 czasu polskiego");
        LinesOf(entry).ShouldBe(
        [
            "Tekst sprzed włączenia historii",
            "Zapisane przez: Frodo",
            "Zatwierdzone przez: Gandalf, około 2026-12-20 13:30 czasu polskiego"
        ]);
    }

    [Fact]
    public void Render_ABackfilledDraftApprovedLater_MarksOnlyItsOwnTimeAsApproximate()
    {
        IElement entry = RenderEntry(Entry(Proposal("Tekst") with { Origin = TranslationProposalOrigin.Backfill }));

        entry.QuerySelector(".history-time")!.TextContent.ShouldBe("około 2026-12-20 13:30 czasu polskiego");
        LinesOf(entry)[^1].ShouldBe("Zatwierdzone przez: Gandalf, 2026-12-22 00:05 czasu polskiego");
    }

    [Theory]
    [InlineData(true, "W grze")]
    [InlineData(false, "Poza grą")]
    public void Render_TheLiveText_SaysWhetherItIsInTheGame(bool isLiveTextInTheGame, string badge)
    {
        IElement entry = RenderEntry(Entry(Proposal("Tekst") with { IsLive = true }), isLiveTextInTheGame);

        BadgesOf(entry).ShouldBe(["Zatwierdzona", badge]);
    }

    [Theory]
    [InlineData(true, "badge badge-success")]
    [InlineData(false, "badge badge-danger")]
    public void Render_TheLiveText_ColoursItsBadgeByWhetherItIsInTheGame(bool isLiveTextInTheGame, string liveBadge)
    {
        IElement entry = RenderEntry(Entry(Proposal("Tekst") with { IsLive = true }), isLiveTextInTheGame);

        entry.QuerySelectorAll(".badge").Select(badge => badge.ClassName).ShouldBe(["badge badge-neutral", liveBadge]);
    }

    [Fact]
    public void Render_AnEntryOfAKindItDoesNotKnow_ShowsAPlainLineWithItsTimeAndAuthor()
    {
        IElement entry = RenderEntry(new TranslationHistoryEntryResponse("status-change", SavedAt, Person("Admin")));

        entry.QuerySelector(".history-time")!.TextContent.ShouldBe("2026-12-20 13:30 czasu polskiego");
        LinesOf(entry).ShouldBe(["Inna zmiana wiersza: Admin"]);
        entry.QuerySelectorAll(".badge, .editor-source, button").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AnEntryOfAKindItDoesNotKnowThatCarriesAProposal_StillShowsOnlyThePlainLine()
    {
        // The kind says how to read an entry, so a newer API may put a proposal on another kind (spec 0014).
        IElement entry = RenderEntry(Entry(Proposal("Tekst", approvable: true)) with { Kind = "status-change" });

        LinesOf(entry).ShouldBe(["Inna zmiana wiersza: Frodo"]);
        entry.QuerySelectorAll(".badge, .editor-source, button").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AnOlderApprovedTextWithTheLink_ShowsAButtonThatSendsItsId()
    {
        TranslationHistoryProposalResponse proposal = Proposal("Tekst", approvable: true);

        IElement entry = RenderEntry(Entry(proposal));

        IElement button = entry.QuerySelectorAll("button").ShouldHaveSingleItem();
        button.TextContent.ShouldBe("Przywróć tę wersję");
        button.GetAttribute("type").ShouldBe("submit");
        button.GetAttribute("name").ShouldBe(RestoreField);
        button.GetAttribute("value").ShouldBe(proposal.Id.Value.ToString());
        entry.QuerySelector($"#{button.GetAttribute("aria-describedby")}")!.TextContent.ShouldContain("2026-12-20 13:30");
    }

    [Theory]
    [InlineData(TranslationProposalOutcome.Approved, false, false)]
    [InlineData(TranslationProposalOutcome.Approved, true, true)]
    [InlineData(TranslationProposalOutcome.Waiting, false, true)]
    public void Render_ATextThatIsNoRestore_ShowsNoButton(TranslationProposalOutcome outcome, bool isLive, bool approvable)
    {
        // No link; the live text of a row in "Do ponownego sprawdzenia"; the waiting text. The approve form has
        // the buttons of the last two.
        IElement entry = RenderEntry(
            Entry(Proposal("Tekst", approvable) with { Outcome = outcome, IsLive = isLive }), isLiveTextInTheGame: false);

        entry.QuerySelectorAll("button").ShouldBeEmpty();
    }

    [Fact]
    public void Render_OnAMiddlePage_LinksToTheNewerAndTheOlderEntries()
    {
        IRenderedComponent<TranslationHistoryPanel> panel = RenderPanel(new PaginationResponse<TranslationHistoryEntryResponse>
        {
            Items = [Entry(Proposal("Tekst"))],
            Page = 2,
            PageSize = 1,
            TotalCount = 3,
            Links = [Link(Rels.FirstPage), Link(Rels.PreviousPage), Link(Rels.NextPage), Link(Rels.LastPage)]
        });

        panel.Find(".panel-aside").TextContent.ShouldBe("3");
        panel.Find("nav.pager a[rel=prev]").GetAttribute("href").ShouldBe("page-1");
        panel.Find("nav.pager a[rel=next]").GetAttribute("href").ShouldBe("page-3");
        panel.Find(".pager-status").TextContent.ShouldBe("Strona 2 z 3");
    }

    [Theory]
    [InlineData(1, Rels.NextPage, "a[rel=next]", "a[rel=prev]")]
    [InlineData(2, Rels.PreviousPage, "a[rel=prev]", "a[rel=next]")]
    public void Render_OnTheFirstOrTheLastPage_LinksOnlyWhereTheServerDoes(int page, string rel, string link, string noLink)
    {
        IRenderedComponent<TranslationHistoryPanel> panel = RenderPanel(new PaginationResponse<TranslationHistoryEntryResponse>
        {
            Items = [Entry(Proposal("Tekst"))],
            Page = page,
            PageSize = 1,
            TotalCount = 2,
            Links = [Link(rel)]
        });

        panel.FindAll($"nav.pager {link}").Count.ShouldBe(1);
        panel.FindAll($"nav.pager {noLink}").ShouldBeEmpty();
        panel.FindAll("nav.pager .is-disabled").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_WhenEverythingFitsOnOnePage_ShowsNoPager()
    {
        IRenderedComponent<TranslationHistoryPanel> panel = RenderPanel(OnePage(Entry(Proposal("Tekst"))));

        panel.FindAll("nav.pager").ShouldBeEmpty();
    }

    [Fact]
    public void Render_PastTheLastPage_SaysSoAndLinksToTheNewestEntries()
    {
        IRenderedComponent<TranslationHistoryPanel> panel = RenderPanel(new PaginationResponse<TranslationHistoryEntryResponse>
        {
            Items = [],
            Page = 9,
            PageSize = 20,
            TotalCount = 3,
            Links = [Link(Rels.FirstPage), Link(Rels.PreviousPage)]
        });

        panel.Find(".panel-body").TextContent.ShouldContain("Na tej stronie historii nie ma żadnego wpisu.");
        IElement back = panel.FindAll(".panel-body a").ShouldHaveSingleItem();
        back.TextContent.ShouldBe("Pokaż najnowsze wpisy");
        back.GetAttribute("href").ShouldBe("page-1");
    }

    private static List<string> LinesOf(IElement entry) =>
        entry.QuerySelectorAll(".history-entry-people p").Select(line => line.TextContent).ToList();

    private static List<string> BadgesOf(IElement entry) =>
        entry.QuerySelectorAll(".badge").Select(badge => badge.TextContent.Trim()).ToList();

    private static LinkDto Link(string rel) => new($"https://tms.example/hateoas/{rel}", rel, "GET");

    private static TranslatorSummaryResponse Person(string displayName) => new(TranslatorId.Create(), displayName);

    private static TranslationHistoryEntryResponse Entry(TranslationHistoryProposalResponse proposal) =>
        new(TranslationHistoryEntryKinds.Proposal, SavedAt, Person("Frodo")) { Proposal = proposal };

    /// <summary>A plain save that Gandalf approved and that a newer text has replaced in the game.</summary>
    private static TranslationHistoryProposalResponse Proposal(string text, bool approvable = false) =>
        new(
            TranslationProposalId.Create(),
            text,
            TranslationProposalOrigin.Save,
            CopiedFromProposalId: null,
            CopiedFromCreatedAt: null,
            TranslationProposalOutcome.Approved,
            Person("Gandalf"),
            DecidedAt,
            IsLive: false)
        {
            Links = approvable ? [new LinkDto(ApproveHref, Rels.Approve, "POST")] : []
        };

    private static PaginationResponse<TranslationHistoryEntryResponse> OnePage(TranslationHistoryEntryResponse entry) =>
        new() { Items = [entry], Page = 1, PageSize = 20, TotalCount = 1 };

    private IElement RenderEntry(TranslationHistoryEntryResponse entry, bool isLiveTextInTheGame = true) =>
        RenderPanel(OnePage(entry), isLiveTextInTheGame).Find("li.history-entry");

    private IRenderedComponent<TranslationHistoryPanel> RenderPanel(
        PaginationResponse<TranslationHistoryEntryResponse> history,
        bool isLiveTextInTheGame = true) =>
        Render<TranslationHistoryPanel>(parameters => parameters
            .Add(panel => panel.History, history)
            .Add(panel => panel.IsLiveTextInTheGame, isLiveTextInTheGame)
            .Add(panel => panel.OffersRestore, static entry => TranslationHistoryDisplay.RestoreLink(entry) is not null)
            .Add(panel => panel.PageHref, page => $"page-{page}")
            .Add(panel => panel.RestoreFieldName, RestoreField));
}

using System.Globalization;
using AngleSharp.Dom;
using Bunit.TestDoubles;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using EditorComponent = LotroKoniecDev.Frontend.Components.Pages.Editor.Editor;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

/// <summary>
/// Pins what the <see cref="PlaceholderAnalyzer"/> and <see cref="TranslationSlipChecker"/> tests cannot
/// reach: the placeholder highlight, the count warning and the slip warnings on the rendered page. It also
/// covers the redirect after post (#321) and the recovery form a failed save leaves (#1122).
/// </summary>
public sealed class EditorTests : BunitContext
{
    private const string Token = "<--DO_NOT_TOUCH!-->";

    // Distinctive hrefs, so a test can prove the editor follows the link.
    private const string SaveHref = "https://tms.example/hateoas/translations";
    private const string ApproveHref = "https://tms.example/hateoas/translations/abc/approve";
    private const string SameSourceTextHref = "https://tms.example/hateoas/translations/abc/same-source-text";
    private static readonly Guid WaitingProposalId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5c1");
    private static readonly Guid LiveProposalId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5c2");
    private static readonly DateTimeOffset RowUpdatedAt = new(2026, 11, 28, 12, 30, 15, 123, TimeSpan.Zero);

    /// <summary>Every list field away from its default, in the order the list writes them (#1452).</summary>
    private const string ListState = "page=2&search=Frodo%20%26%20Sam&match=WholeText&status=Draft&conflictsOnly=true&mine=true&pageSize=25";

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    public EditorTests()
    {
        Services.AddAntiforgery();
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.Translations));
        Services.AddScoped<TranslationEditorLoader>();
        AddAuthorization().SetAuthorized("Frodo");
    }

    [Fact]
    public void Render_WhenSourceHasMarkers_HighlightsEveryPlaceholderMarkerInTheEnglishSource()
    {
        StubLoad(BuildDetail(
            sourceText: $"You gained {Token} of {Token}.",
            translatedText: $"Zdobyto {Token} z {Token}."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IReadOnlyList<IElement> highlights = component.FindAll(".editor-source .ph-token");
        highlights.Count.ShouldBe(2);
        highlights.ShouldAllBe(span => span.TextContent == Token);
    }

    [Fact]
    public void Render_WhenSourceHasNoMarkers_RendersTheSourceWithoutAnyHighlightSpans()
    {
        StubLoad(BuildDetail(sourceText: "Plain English line.", translatedText: "Zwykły polski."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".editor-source").TextContent.ShouldBe("Plain English line.");
        component.FindAll(".editor-source .ph-token").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTranslationDropsAMarker_ShowsThePlaceholderMismatchWarning()
    {
        StubLoad(BuildDetail(
            sourceText: $"You have {Token} of {Token} items.",
            translatedText: $"Masz {Token} przedmiotów."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement warning = component.Find(".status-warning");
        warning.TextContent.ShouldContain("Liczba znaczników się nie zgadza");
    }

    [Fact]
    public void Render_WhenPlaceholderCountsMatch_DoesNotShowTheMismatchWarning()
    {
        StubLoad(BuildDetail(
            sourceText: $"You gained {Token} reputation.",
            translatedText: $"Zdobyto {Token} reputacji."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".status-warning").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenThePolishHasSlips_ShowsOneLinePerSlipAfterThePlaceholderWarningAndAboveTheEditor()
    {
        StubLoad(BuildDetail(
            sourceText: $"You have {Token} of {Token} items[D]",
            translatedText: $"Masz {Token} przedmiotów "));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IReadOnlyList<IElement> warnings = component.FindAll(".status-warning");
        warnings.Count.ShouldBe(2);
        warnings[0].TextContent.ShouldContain("Liczba znaczników się nie zgadza");
        warnings[1].ClassList.ShouldContain("translation-slips");
        warnings[1].QuerySelectorAll("p").Select(line => line.TextContent).ShouldBe(
        [
            "Na końcu tłumaczenia jest spacja, a w angielskim nie ma.",
            "Tekst angielski kończy się znacznikiem [D], a tłumaczenie nie."
        ]);
        warnings[1].NextElementSibling.ShouldNotBeNull().ClassList.ShouldContain("editor-grid");
    }

    [Fact]
    public void Render_WhenTheStoredPolishHasSlips_ShowsThemWithNoStopAndNoMimoTo()
    {
        // The stop comes only from a press of a save button (#1571); a page view shows the slips as advice.
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć"));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".translation-slips").TextContent.ShouldContain("Inny znak na końcu niż w angielskim");
        component.FindAll(".slip-stop").ShouldBeEmpty();
        component.FindAll("button").Select(button => button.TextContent).ShouldNotContain("Zapisz mimo to");
    }

    [Fact]
    public void Render_WhenTheEnglishHasGlossaryTerms_ListsEachWithItsPolishAndNoteUnderTheEnglish()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe", translatedText: "Krzepki Topór") with
        {
            GlossaryTerms = [Term("Stout-axe", "Krzepki Topór", "lud"), Term("Stout-axe", "mocny topór", "broń"), Term("Axe", "topór")]
        });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement panel = component.Find(".editor-source").NextElementSibling.ShouldNotBeNull();
        panel.QuerySelector("h3").ShouldNotBeNull().TextContent.ShouldBe("Terminy z glosariusza");
        panel.QuerySelectorAll("li").Select(term => (
                term.QuerySelector(".glossary-english")!.TextContent,
                term.QuerySelector(".glossary-polish")!.TextContent,
                term.QuerySelector(".glossary-note")?.TextContent))
            .ShouldBe([("Stout-axe", "Krzepki Topór", "lud"), ("Stout-axe", "mocny topór", "broń"), ("Axe", "topór", null)]);
        component.FindAll(".translation-slips").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheEnglishHasNoGlossaryTerm_DrawsNoPanel()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-glossary").ShouldBeEmpty();
        component.Markup.ShouldNotContain("Terminy z glosariusza");
    }

    [Fact]
    public void Render_WhenTheStoredPolishMissesAnAgreedTerm_ShowsTheWarningAfterTheSlips()
    {
        StubLoad(BuildDetail(sourceText: "The Shirriff waits.", translatedText: "Stróż czeka") with
        {
            GlossaryTerms = [Term("Shirriff", "Szeryf")]
        });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".translation-slips").QuerySelectorAll("p").Select(line => line.TextContent).ShouldBe(
        [
            "Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.",
            "W angielskim jest termin „Shirriff”, a w tłumaczeniu brakuje ustalonego „Szeryf”."
        ]);
        component.FindAll(".slip-stop").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Szeryf\uFFFE czeka.", "Szeryf")]
    [InlineData("Szeryf czeka.", "Szeryf\uFFFE")]
    public void Render_WhenATextHoldsACharacterThatCannotBeNormalized_StillDrawsTheForm(string translatedText, string polishTerm)
    {
        StubLoad(BuildDetail(sourceText: "The Shirriff waits.", translatedText: translatedText) with
        {
            GlossaryTerms = [Term("Shirriff", polishTerm)]
        });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-glossary").ShouldHaveSingleItem();
        component.Markup.ShouldNotContain("a w tłumaczeniu brakuje ustalonego");
    }

    [Fact]
    public void Render_WhenThePolishHasAnEnterAndAnInvisibleCharacter_ShowsALineForEach()
    {
        StubLoad(BuildDetail(sourceText: "Hello there, friend.", translatedText: "Cześć\r\nwam\u200B, przyjacielu."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".translation-slips").QuerySelectorAll("p").Select(line => line.TextContent).ShouldBe(
        [
            @"W tłumaczeniu jest Enter. Nową linię w grze robi wpisane \n, nie Enter.",
            "W tłumaczeniu jest niewidoczny znak, którego nie ma w angielskim: U+200B (po „Cześć wam”)."
        ]);
    }

    [Fact]
    public void Render_WhenThePolishMatchesTheEnglishOnEveryPoint_ShowsNoSlipWarning()
    {
        StubLoad(BuildDetail(sourceText: "'The Age of the Elves is over.'", translatedText: "'Czas elfów dobiegł końca.'"));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".translation-slips").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheRowHasNoPolishYet_ShowsNoSlipWarning()
    {
        StubLoad(BuildDetail(sourceText: " 'Hello.' [D] ", translatedText: null));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".translation-slips").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheRowIsReadOnly_StillShowsItsSlipsToTheReader()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć", canEdit: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".translation-slips").TextContent.ShouldContain("Inny znak na końcu niż w angielskim");
    }

    [Fact]
    public void Render_WhenTheRowFailsToLoad_RendersTheLoadErrorInsteadOfTheEditorGrid()
    {
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".error-message").TextContent.ShouldContain("Nie znaleziono.");
        component.FindAll(".editor-grid").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenRowWasInvalidatedByAnUpdate_ShowsTheSupersededEnglishWithItsOwnHighlighting()
    {
        // spec 0001: after a game update the previous English stays visible for comparison.
        StubLoad(BuildDetail(
            sourceText: $"You gained {Token} renown.",
            translatedText: $"Zdobyto {Token} sławy.",
            previousSourceText: $"You earned {Token} renown."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement superseded = component.Find(".editor-superseded .editor-source");
        superseded.TextContent.ShouldBe("You earned <--DO_NOT_TOUCH!--> renown.");
        superseded.QuerySelectorAll(".ph-token").Length.ShouldBe(1);
    }

    [Fact]
    public void Render_WhenRowHasNoPreviousSource_DoesNotRenderTheSupersededBlock()
    {
        StubLoad(BuildDetail(
            sourceText: $"You gained {Token} renown.",
            translatedText: $"Zdobyto {Token} sławy."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-superseded").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenDetailCarriesTheUpsertRel_RendersTheSaveForm()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("textarea#translated").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_SaveForm_CapsTheTextareaAtTheDatPieceLimit()
    {
        // The API rejects a longer text (#598); the browser cap only saves the translator the surprise.
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find("textarea#translated").GetAttribute("maxlength")
            .ShouldBe(DatFormatConstants.MaxTranslatedTextLength.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Render_WhenDetailLacksTheUpsertRel_HidesTheSaveFormAndShowsTheReadOnlyNote()
    {
        // A soft-removed row advertises only `self` and `history`; the editor must offer no way to edit it.
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("textarea#translated").ShouldBeEmpty();
        component.FindAll(".text-dim").ShouldContain(note => note.TextContent.Contains("tylko do odczytu"));
    }

    [Fact]
    public void Render_WhenDetailCarriesTheUpsertAndApproveRels_PutsTheGuideLinksBetweenTheSaveAndTheApproveForms()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true, canApprove: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement saveForm = component.Find("textarea#translated").Closest("form").ShouldNotBeNull();
        IElement line = saveForm.NextElementSibling.ShouldNotBeNull();
        line.ClassList.ShouldContain("guide-links");
        line.NextElementSibling.ShouldNotBeNull().ClassList.ShouldContain("editor-approve");
    }

    [Fact]
    public void Render_WhenDetailLacksTheUpsertRel_ShowsNoGuideLinks()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".guide-links").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenDetailCarriesTheApproveRel_ShowsTheApproveButton()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canApprove: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-approve").Count.ShouldBe(1);
        IElement button = component.Find(".editor-approve button");
        button.TextContent.ShouldContain("Zatwierdź");
        button.GetAttribute("name").ShouldBe("ProposalIdField");
        button.GetAttribute("value").ShouldBe(WaitingProposalId.ToString());
        component.Find(".editor-approve input[name=UpdatedAtField]").GetAttribute("value")
            .ShouldBe(RowUpdatedAt.ToString("O", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Render_ForAnApprovedRowWithAWaitingChange_ShowsTheTextInTheGameTheBadgeAndOneApproveButton()
    {
        // A save on an approved row keeps its text in the game (spec 0014); only the waiting one can be approved.
        TranslationDetailResponse detail = BuildDetail(sourceText: "Hello.", translatedText: "Cześć.") with
        {
            Status = TranslationStatus.Approved,
            LiveProposal = Proposal(LiveProposalId, "Cześć.", "Bilbo", TranslationProposalOutcome.Approved, approvable: false),
            WaitingProposal = Proposal(WaitingProposalId, "Witaj.", "Frodo", TranslationProposalOutcome.Waiting, approvable: true)
        };
        StubLoad(detail);

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".editor-live h3").TextContent.ShouldBe("Tekst w grze");
        component.Find(".editor-live .editor-source").TextContent.ShouldBe("Cześć.");
        component.Find(".editor-live .editor-proposal-author").TextContent.ShouldContain("Bilbo");
        component.Find("textarea#translated").TextContent.ShouldBe("Witaj.");
        component.Markup.ShouldContain("Poprawka czeka");
        component.FindAll(".editor-approve button")
            .Select(approve => (approve.GetAttribute("value"), approve.TextContent.Trim()))
            .ShouldBe([(WaitingProposalId.ToString(), "Zatwierdź")]);
    }

    [Fact]
    public void Render_ForANeedsReviewRowWithAWaitingChange_CallsTheLastApprovedTextOutOfTheGameAndOffersBothApprovals()
    {
        // The row is out of the game file until someone approves it again (ADR-0047, wiki Mechanizm-diff).
        TranslationDetailResponse detail = BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", previousSourceText: "Hi.") with
        {
            Status = TranslationStatus.NeedsReview,
            LiveProposal = Proposal(LiveProposalId, "Cześć.", "Bilbo", TranslationProposalOutcome.Approved, approvable: true),
            WaitingProposal = Proposal(WaitingProposalId, "Witaj.", "Frodo", TranslationProposalOutcome.Waiting, approvable: true)
        };
        StubLoad(detail);

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".editor-live h3").TextContent.ShouldBe("Ostatni zatwierdzony tekst (poza grą)");
        component.Markup.ShouldNotContain("Tekst w grze");
        component.FindAll(".editor-approve button")
            .Select(approve => (approve.GetAttribute("value"), approve.TextContent.Trim()))
            .ShouldBe([(WaitingProposalId.ToString(), "Zatwierdź"), (LiveProposalId.ToString(), "Zatwierdź ponownie stary tekst")]);
    }

    [Fact]
    public void Render_ForADraft_NamesTheAuthorOfItsTextAndNoApprover()
    {
        // An approver the data still holds belongs to an older text on any status but Zatwierdzone (#1544).
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.") with { Approver = Translator("Gandalf") });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-proposal-author").Select(line => line.TextContent.Trim()).ShouldBe(["Zapisane przez: Frodo"]);
        component.FindAll(".editor-proposal-approver").ShouldBeEmpty();
        component.Markup.ShouldNotContain("Gandalf");
    }

    [Fact]
    public void Render_ForAnApprovedRowWithNothingWaiting_NamesWhoSavedAndWhoApprovedTheText()
    {
        StubLoad(ApprovedDetail());

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-proposal-author").Select(line => line.TextContent.Trim()).ShouldBe(["Zapisane przez: Bilbo"]);
        component.FindAll(".editor-proposal-approver").Select(line => line.TextContent.Trim()).ShouldBe(["Zatwierdzone przez: Gandalf"]);
    }

    [Fact]
    public void Render_ForAnApprovedRowWithAWaitingChange_NamesEachTextsAuthorAndTheLiveTextsApproverOnce()
    {
        StubLoad(ApprovedDetail() with
        {
            WaitingProposal = Proposal(WaitingProposalId, "Witaj.", "Frodo", TranslationProposalOutcome.Waiting, approvable: false)
        });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".editor-live .editor-proposal-author").TextContent.Trim().ShouldBe("Zapisane przez: Bilbo");
        component.Find(".editor-live .editor-proposal-approver").TextContent.Trim().ShouldBe("Zatwierdzone przez: Gandalf");
        component.FindAll(".editor-proposal-approver").Count.ShouldBe(1);
        component.FindAll(".panel-body > .editor-proposal-captions .editor-proposal-author").Select(line => line.TextContent.Trim())
            .ShouldBe(["Zapisane przez: Frodo"]);
    }

    [Fact]
    public void Render_ForANeedsReviewRowWithOnlyALiveText_NamesItsAuthorButNoApprover()
    {
        StubLoad(ApprovedDetail() with { Status = TranslationStatus.NeedsReview, PreviousSourceText = "Hi." });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-proposal-author").Select(line => line.TextContent.Trim()).ShouldBe(["Zapisane przez: Bilbo"]);
        component.FindAll(".editor-proposal-approver").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ForANeedsReviewRowWithAWaitingChange_NamesEachTextsAuthorButNoApprover()
    {
        StubLoad(ApprovedDetail() with
        {
            Status = TranslationStatus.NeedsReview,
            PreviousSourceText = "Hi.",
            WaitingProposal = Proposal(WaitingProposalId, "Witaj.", "Frodo", TranslationProposalOutcome.Waiting, approvable: false)
        });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".editor-live .editor-proposal-author").TextContent.Trim().ShouldBe("Zapisane przez: Bilbo");
        component.FindAll(".panel-body > .editor-proposal-captions .editor-proposal-author").Select(line => line.TextContent.Trim())
            .ShouldBe(["Zapisane przez: Frodo"]);
        component.FindAll(".editor-proposal-approver").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ForANeedsReviewRowWithOnlyAWaitingText_NamesItsAuthor()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", previousSourceText: "Hi.") with
        {
            Status = TranslationStatus.NeedsReview,
            Approver = Translator("Gandalf")
        });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-proposal-author").Select(line => line.TextContent.Trim()).ShouldBe(["Zapisane przez: Frodo"]);
        component.FindAll(".editor-proposal-approver").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Render_ForARowWithNoPolish_NamesNobody(string? translatedText)
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: translatedText) with { Status = TranslationStatus.Untranslated });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-proposal-captions").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ForAReadOnlyApprovedRow_NamesWhoSavedAndWhoApprovedTheText()
    {
        StubLoad(ApprovedDetail() with { Links = [] });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".editor-read-only").TextContent.ShouldBe("Cześć.");
        component.FindAll(".editor-proposal-author").Select(line => line.TextContent.Trim()).ShouldBe(["Zapisane przez: Bilbo"]);
        component.FindAll(".editor-proposal-approver").Select(line => line.TextContent.Trim()).ShouldBe(["Zatwierdzone przez: Gandalf"]);
    }

    [Fact]
    public void Render_ForALongName_ShowsItWhole()
    {
        // CSS wraps it inside the panel; the browser suite checks that it fits (#1544).
        string longName = new('a', 150);
        StubLoad(ApprovedDetail() with
        {
            Submitter = Translator(longName),
            Approver = Translator(longName),
            LiveProposal = Proposal(LiveProposalId, "Cześć.", longName, TranslationProposalOutcome.Approved, approvable: false)
        });

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".editor-proposal-author").TextContent.Trim().ShouldBe($"Zapisane przez: {longName}");
        component.Find(".editor-proposal-approver").TextContent.Trim().ShouldBe($"Zatwierdzone przez: {longName}");
    }

    [Theory]
    [InlineData(TranslationStatus.NeedsReview, "Poza grą")]
    [InlineData(TranslationStatus.Approved, "W grze")]
    public void Render_ForARowWithOnlyALiveText_SaysWhetherItIsInTheGame(TranslationStatus status, string expectedAside)
    {
        TranslationDetailResponse detail = BuildDetail(sourceText: "Hello.", translatedText: "Cześć.") with
        {
            Status = status,
            LiveProposal = Proposal(LiveProposalId, "Cześć.", "Bilbo", TranslationProposalOutcome.Approved, approvable: false),
            WaitingProposal = null
        };
        StubLoad(detail);

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".panel-aside").Select(aside => aside.TextContent.Trim()).ShouldContain(expectedAside);
    }

    [Fact]
    public void Render_ForARowWithPolishAndNoSaveLink_ShowsTheTextReadOnly()
    {
        // No save link and no proposals: the editor falls back to the row's own text.
        TranslationDetailResponse detail = BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: false) with
        {
            WaitingProposal = null
        };
        StubLoad(detail);

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("textarea#translated").ShouldBeEmpty();
        component.Find(".editor-read-only").TextContent.ShouldBe("Cześć.");
        component.Find(".panel-body > .text-dim").TextContent.ShouldBe("Ten wiersz jest tylko do odczytu.");
        component.FindAll("form button").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ForARowWithNothingToTranslate_SaysWhyItIsReadOnlyAndOffersNoForm()
    {
        TranslationDetailResponse detail = BuildDetail(sourceText: "DNT - Blah!", translatedText: null, canEdit: false) with
        {
            Status = TranslationStatus.NothingToTranslate
        };
        StubLoad(detail);

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".panel-body > .text-dim").TextContent
            .ShouldBe("W tekście angielskim nie ma nic do przetłumaczenia, więc ten wiersz jest tylko do odczytu.");
        component.FindAll(".panel-aside").Select(aside => aside.TextContent.Trim()).ShouldBe(["Oryginał", "Tylko do odczytu"]);
        component.Find(".results-meta .badge").TextContent.Trim().ShouldBe("Nie do tłumaczenia");
        component.FindAll("textarea").ShouldBeEmpty();
        component.FindAll("form button").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenDetailLacksTheApproveRel_HidesTheApproveButton()
    {
        // A caller who is not an admin: only the missing rel hides the button.
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canApprove: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll(".editor-approve").ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_WhenSucceeds_RedirectsToTheRowWithASavedFlagFollowingTheUpsertLinkHref()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(SaveHref, Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(BuildDetail("Hello.", "Cześć.", canEdit: true)));
        BunitNavigationManager navigation = Navigation();
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        // The fixture carries the upsert rel but not the approve rel, so the save form is the only form.
        await component.Find("form").SubmitAsync();

        // Only a PUT to the loaded row's upsert href is stubbed to succeed, so the redirect proves it was
        // followed.
        navigation.Uri.ShouldEndWith($"/editor/{id}?saved=true");
    }

    [Fact]
    public void Render_WhenSavedFlagIsInTheQuery_ShowsTheSaveConfirmation()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true));
        Navigation().NavigateTo($"/editor/{id}?saved=true");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".status-message.status-success").TextContent.ShouldContain("Tłumaczenie zapisano");
    }

    [Theory]
    [InlineData("saved", "Tłumaczenie zapisano.")]
    [InlineData("approved", "Tłumaczenie zatwierdzono i dołączono do dystrybucji.")]
    public void Render_WhenTheRowFailsToLoadAfterTheRedirect_StillShowsTheConfirmationAboveTheLoadError(
        string successFlag,
        string confirmation)
    {
        // If the row cannot be loaded again, the translator must still see that the save worked (#1122).
        Guid id = Guid.NewGuid();
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));
        Navigation().NavigateTo($"/editor/{id}?{successFlag}=true");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".status-message.status-success").TextContent.ShouldContain(confirmation);
        component.Find(".error-message").TextContent.ShouldContain("Nie znaleziono.");
    }

    [Fact]
    public async Task Save_WhenSaveFails_DoesNotRedirectAndShowsTheErrorInline()
    {
        // A rejected save does not redirect, so the error and the form stay on screen.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Zapis odrzucony." }));
        BunitNavigationManager navigation = Navigation();
        string uriBeforeSubmit = navigation.Uri;
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        await component.Find("form").SubmitAsync();

        navigation.Uri.ShouldBe(uriBeforeSubmit);
        component.Find(".status-message.status-error").TextContent.ShouldContain("Zapis odrzucony.");
        component.FindAll("textarea#translated").Count.ShouldBe(1);
    }

    [Fact]
    public async Task Save_WhenTheApiRejectsAnEmptyTranslation_ShowsPolishAndNotTheApiEnglish()
    {
        // #548: the API's English "Validation Error" must not reach the Polish page.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new()
            {
                Title = "Validation Error",
                Detail = "'Translated Text' must not be empty.",
                Status = 400,
                Extensions = { ["errorCode"] = "Translations.Validation" }
            }));
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        await component.Find("form").SubmitAsync();

        IElement error = component.Find(".status-message.status-error");
        error.QuerySelector(".problem-headline")!.TextContent
            .ShouldBe("Tłumaczenie nie może być puste i nie może przekraczać dozwolonej długości.");
        error.QuerySelector(".problem-headline")!.TextContent.ShouldNotContain("Validation Error");
    }

    [Fact]
    public async Task Approve_WhenThePostNamesNoProposal_SendsNothingAndSaysTheTextChanged()
    {
        // A bUnit submit binds no form field, so the post carries neither the proposal nor the time.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canApprove: true));
        BunitNavigationManager navigation = Navigation();
        string uriBeforeSubmit = navigation.Uri;
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        await component.Find(".editor-approve").SubmitAsync();

        navigation.Uri.ShouldBe(uriBeforeSubmit);
        component.Find(".status-message.status-error").TextContent.ShouldContain("Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie zatwierdzono.");
        await _client.DidNotReceive().PostApiResultAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Approve_WhenFailsWhileASavedFlagLingers_SuppressesTheStaleSaveBannerAndShowsTheError()
    {
        // `?saved=true` from an earlier save is still in the URL.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canApprove: true));
        Navigation().NavigateTo($"/editor/{id}?saved=true");
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        await component.Find(".editor-approve").SubmitAsync();

        component.Find(".status-message.status-error").TextContent.ShouldContain("Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie zatwierdzono.");
        component.Markup.ShouldNotContain("Tłumaczenie zapisano");
    }

    [Fact]
    public async Task Save_WhenSaveFailsAndTheRowCannotBeReloaded_KeepsTheDraftInAResubmittableRecoveryForm()
    {
        // When the reload and the PUT both fail, the text comes back in a form that can be sent again.
        // The first GET succeeds, so the form renders; every later GET, the reload, fails.
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                ApiResult.Success(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true)),
                ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Zapis odrzucony." }));
        IRenderedComponent<EditorComponent> component = RenderEditor();

        await component.Find("form").SubmitAsync();
        // The state a real resubmit arrives in: the draft is kept and the load fails.
        component.Render();

        component.Find(".error-message").TextContent.ShouldContain("Zapis odrzucony.");
        IElement recoveryForm = component.Find("form");
        recoveryForm.QuerySelectorAll("textarea[name=DraftField]").Length.ShouldBe(1);
        recoveryForm.QuerySelector("button[type=submit]")!.TextContent.ShouldContain("Zapisz ponownie");
        component.FindAll(".editor-grid").ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_RecoveryFormOnARowWithAPlace_OffersOnlySaveAgain()
    {
        // The recovery form keeps only "Zapisz ponownie", also on a row opened from the list (spec 0018, #1585).
        Guid id = Guid.NewGuid();
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                ApiResult.Success(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true)),
                ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Zapis odrzucony." }));
        Navigation().NavigateTo($"/editor/{id}?{ListState}&place=azoxOjI");
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        await component.Find("form").SubmitAsync();
        component.Render();

        component.FindAll("form button[type=submit]").Select(button => button.TextContent).ShouldBe(["Zapisz ponownie"]);
    }

    [Fact]
    public async Task Save_RecoveryForm_CapsItsTextareaAtTheDatPieceLimitToo()
    {
        // The recovery textarea is a separate control in Editor.razor, so its limit is pinned on its own.
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                ApiResult.Success(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true)),
                ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Zapis odrzucony." }));
        IRenderedComponent<EditorComponent> component = RenderEditor();

        await component.Find("form").SubmitAsync();
        component.Render();

        component.Find("textarea#translated-recovery").GetAttribute("maxlength")
            .ShouldBe(DatFormatConstants.MaxTranslatedTextLength.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Save_FromTheRecoveryFormWithNoLoadedRow_SendsNoSaveAndShowsTheLoadProblem()
    {
        // Only the row offers its save address, so with no row there is nothing to send, and no guessed or
        // posted address stands in for it (#610, #1588).
        Guid id = Guid.NewGuid();
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(
                ApiResult.Success(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true)),
                ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Zapis odrzucony." }));
        BunitNavigationManager navigation = Navigation();
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        // The first submit is rejected, then the reload fails, so the recovery form has no row.
        await component.Find("form").SubmitAsync();
        component.Render();
        await component.Find("form").SubmitAsync();

        // Only the first submit's PUT: the resubmit never reached the client.
        await _client.Received(1).PutApiResultAsync<TranslationDetailResponse>(
            Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        component.Find(".error-message").TextContent.ShouldContain("Nie znaleziono.");
        component.FindAll("textarea#translated-recovery").Count.ShouldBe(1);
        navigation.Uri.ShouldNotContain("saved=true");
    }

    [Fact]
    public void Render_WhenApprovedFlagIsInTheQuery_ShowsTheApproveConfirmation()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canApprove: true));
        Navigation().NavigateTo($"/editor/{id}?approved=true");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".status-message.status-success").TextContent.ShouldContain("Tłumaczenie zatwierdzono");
    }

    [Fact]
    public void Render_WhenOtherRowsShareTheEnglishWithOtherPolish_ListsThemWithStatusAndSaverUnderAWarning()
    {
        // #1347: the ticket's example, opened on the approved row.
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        TranslationId draftId = TranslationId.Create(Guid.NewGuid());
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [
                Other(draftId, 127768437, "Krzepki Topornik", TranslationStatus.Draft, "Gimli"),
                Other(TranslationId.Create(Guid.NewGuid()), 204170133, "Wytrzymały topór", TranslationStatus.Draft, "Elrohir")
            ],
            TotalCount: 2,
            HasConflictingTranslations: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement panel = component.Find("section.same-source");
        panel.QuerySelector("h2")!.TextContent.ShouldBe("Inne wiersze z tym samym tekstem");
        panel.QuerySelector(".same-source-conflict")!.TextContent.ShouldContain("różne tłumaczenia polskie");
        IHtmlCollection<IElement> rows = panel.QuerySelectorAll("tbody tr");
        rows.Length.ShouldBe(2);
        rows[0].TextContent.ShouldContain("127768437");
        rows[0].TextContent.ShouldContain("Krzepki Topornik");
        rows[0].TextContent.ShouldContain("Wersja robocza");
        rows[0].TextContent.ShouldContain("Gimli");
        rows[0].QuerySelector("td.col-actions a")!.GetAttribute("href").ShouldBe($"/editor/{draftId.Value}");
        rows[1].TextContent.ShouldContain("Wytrzymały topór");
        rows[1].TextContent.ShouldContain("Elrohir");
        panel.QuerySelectorAll(".same-source-capped").Length.ShouldBe(0);
    }

    [Fact]
    public void Render_WhenTheOtherRowsAgree_ListsThemWithoutTheWarning()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Topór wojenny", TranslationStatus.Approved, "Gimli")],
            TotalCount: 1,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find("section.same-source tbody tr").TextContent.ShouldContain("Topór wojenny");
        component.FindAll(".same-source-conflict").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenAnotherRowsSaverHasALongName_MarksItForTheCutAndKeepsTheWholeNameInTheTitle()
    {
        // The same rule as the list's column (#1544): a name of 150 letters must not widen the panel's table.
        string longName = new('a', 150);
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Topór wojenny", TranslationStatus.Approved, longName)],
            TotalCount: 1,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement name = component.Find("section.same-source tbody td.col-author span.author-name");
        name.TextContent.ShouldBe(longName);
        name.GetAttribute("title").ShouldBe(longName);
    }

    [Fact]
    public void Render_WhenAnotherRowIsUntranslated_ShowsADashForItsPolishAndItsSaver()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [new SameSourceTextItemResponse(
                TranslationId.Create(Guid.NewGuid()), 620756996, 2, null, TranslationStatus.Untranslated, null)],
            TotalCount: 1,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IHtmlCollection<IElement> cells = component.Find("section.same-source tbody tr").QuerySelectorAll("td");
        cells[2].TextContent.Trim().ShouldBe("—");
        cells[4].TextContent.Trim().ShouldBe("—");
    }

    [Fact]
    public void Render_WhenNoOtherRowSharesTheEnglish_DrawsNoPanelAndNoNotice()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse([], TotalCount: 0, HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("section.same-source").ShouldBeEmpty();
        component.FindAll(".same-source-unavailable").ShouldBeEmpty();
        component.FindAll(".editor-grid").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_WhenThePanelFailsToLoad_KeepsTheEditorAndShowsAShortNotice()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", canEdit: true, hasSameSourceText: true));
        StubSameSourceTextFailure();

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".same-source-unavailable").TextContent.ShouldContain("Nie udało się wczytać innych wierszy");
        component.FindAll("textarea#translated").Count.ShouldBe(1);
        component.FindAll(".error-message").ShouldBeEmpty();
        component.FindAll("section.same-source").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheRowLacksTheSameSourceTextRel_NeverAsksForThePanel()
    {
        // The server leaves the rel out for a removed row, so no request may be built without it.
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny"));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("section.same-source").ShouldBeEmpty();
        _client.DidNotReceive().GetApiResultAsync<SameSourceTextTranslationsResponse>(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_WhenTheApiRefusesThePost_KeepsThePanelBesideTheError()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Krzepki Topornik", TranslationStatus.Draft, "Gimli")],
            TotalCount: 1,
            HasConflictingTranslations: true));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Zapis odrzucony." }));
        IRenderedComponent<EditorComponent> component = RenderEditorOnAPost(Guid.NewGuid());

        await component.Find("form").SubmitAsync();

        component.Find(".status-message.status-error").TextContent.ShouldContain("Zapis odrzucony.");
        component.Find("section.same-source tbody tr").TextContent.ShouldContain("Krzepki Topornik");
    }

    [Fact]
    public async Task Approve_WhenRefusedOnAPost_KeepsThePanelBesideTheError()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", canApprove: true, hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Krzepki Topornik", TranslationStatus.Draft, "Gimli")],
            TotalCount: 1,
            HasConflictingTranslations: true));
        IRenderedComponent<EditorComponent> component = RenderEditorOnAPost(Guid.NewGuid());

        await component.Find(".editor-approve").SubmitAsync();

        component.Find(".status-message.status-error").TextContent.ShouldContain("Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie zatwierdzono.");
        component.Find("section.same-source tbody tr").TextContent.ShouldContain("Krzepki Topornik");
    }

    [Fact]
    public async Task Save_WhenTheSaveSucceedsOnAPost_RedirectsWithoutAskingForThePanel()
    {
        // The GET after the redirect loads the panel, so a good post must not pay for it too.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Krzepki Topornik", TranslationStatus.Draft, "Gimli")],
            TotalCount: 1,
            HasConflictingTranslations: true));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(SaveHref, Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(BuildDetail("Stout-axe[D]", "Topór wojenny", hasSameSourceText: true)));
        BunitNavigationManager navigation = Navigation();
        IRenderedComponent<EditorComponent> component = RenderEditorOnAPost(id);

        await component.Find("form").SubmitAsync();

        navigation.Uri.ShouldEndWith($"/editor/{id}?saved=true");
        await _client.DidNotReceive().GetApiResultAsync<SameSourceTextTranslationsResponse>(
            Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_WhenThePanelFailsOnAPostAndTheApiRefusesTheSave_ShowsThePanelNoticeBesideTheErrorAndTheForm()
    {
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceTextFailure();
        _client
            .PutApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Zapis odrzucony." }));
        IRenderedComponent<EditorComponent> component = RenderEditorOnAPost(Guid.NewGuid());

        await component.Find("form").SubmitAsync();

        component.Find(".status-message.status-error").TextContent.ShouldContain("Zapis odrzucony.");
        component.Find(".same-source-unavailable").TextContent.ShouldContain("Nie udało się wczytać innych wierszy");
        component.FindAll("textarea#translated").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_WhenThePanelIsCappedAndThePolishDiffers_LinksToTheConflictListSearchingForTheEnglish()
    {
        StubLoad(BuildDetail(sourceText: "Interrupted!", translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement capped = component.Find(".same-source-capped");
        capped.TextContent.ShouldContain("Pokazano 1 z 60");
        capped.QuerySelector(".same-source-conflict-link")!.GetAttribute("href")
            .ShouldBe("/translations?page=1&search=Interrupted!&conflictsOnly=true");
    }

    [Fact]
    public void Render_WhenThePanelIsCappedAndTheEnglishIsExactlyTheLimit_StillSearchesForIt()
    {
        string limitText = new('a', 200);
        StubLoad(BuildDetail(sourceText: limitText, translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".same-source-conflict-link").GetAttribute("href")
            .ShouldBe($"/translations?page=1&search={limitText}&conflictsOnly=true");
    }

    [Fact]
    public void Render_WhenThePanelIsCappedAndTheEnglishIsLong_LinksToTheWholeConflictList()
    {
        string longText = new('a', 201);
        StubLoad(BuildDetail(sourceText: longText, translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".same-source-conflict-link").GetAttribute("href").ShouldBe("/translations?page=1&conflictsOnly=true");
    }

    [Theory]
    [InlineData("Line one\nline two")]
    [InlineData("Line one\r\nline two")]
    public void Render_WhenThePanelIsCappedAndTheEnglishHasALineBreak_LinksToTheWholeConflictList(string sourceText)
    {
        // The list's search box drops line breaks, so a search for this text would match nothing on the
        // next submit.
        StubLoad(BuildDetail(sourceText: sourceText, translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".same-source-conflict-link").GetAttribute("href").ShouldBe("/translations?page=1&conflictsOnly=true");
    }

    [Fact]
    public void Render_WhenThePanelIsCappedButThePolishAgrees_LinksToAllRowsButNotToTheConflictList()
    {
        StubLoad(BuildDetail(sourceText: "Interrupted!", translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement capped = component.Find(".same-source-capped");
        capped.TextContent.ShouldContain("Pokazano 1 z 60");
        IHtmlCollection<IElement> links = capped.QuerySelectorAll("a");
        links.Length.ShouldBe(1);
        links[0].ClassList.ShouldContain("same-source-all");
    }

    [Fact]
    public void Render_WhenThereAreMoreRowsThanThePanelShows_LinksToAWholeTextSearchForTheEnglish()
    {
        StubLoad(BuildDetail(sourceText: "Interrupted!", translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            OtherRows(50),
            TotalCount: 51,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement link = component.Find(".same-source-capped .same-source-all");
        link.TextContent.ShouldBe("Pokaż wszystkie (51) na liście");
        link.GetAttribute("href").ShouldBe("/translations?page=1&search=Interrupted!&match=WholeText");
    }

    [Fact]
    public void Render_WhenThePanelShowsEveryRow_HasNoLinkToAllRows()
    {
        StubLoad(BuildDetail(sourceText: "Interrupted!", translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            OtherRows(50),
            TotalCount: 50,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.FindAll("section.same-source tbody tr").Count.ShouldBe(50);
        component.FindAll(".same-source-capped").ShouldBeEmpty();
        component.FindAll(".same-source-all").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenThePanelIsCappedAndTheEnglishIsExactlyTheLimit_LinksToAllRows()
    {
        string limitText = new('a', 200);
        StubLoad(BuildDetail(sourceText: limitText, translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".same-source-all").GetAttribute("href")
            .ShouldBe($"/translations?page=1&search={limitText}&match=WholeText");
    }

    [Fact]
    public void Render_WhenThePanelIsCappedAndTheEnglishIsLong_HasNoLinkToAllRows()
    {
        StubLoad(BuildDetail(sourceText: new string('a', 201), translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement capped = component.Find(".same-source-capped");
        capped.TextContent.ShouldContain("Pokazano 1 z 60");
        capped.QuerySelectorAll("a").Length.ShouldBe(0);
    }

    [Theory]
    [InlineData("Line one\nline two")]
    [InlineData("Line one\r\nline two")]
    [InlineData("Line one\rline two")]
    [InlineData("Interrupted!\n")]
    [InlineData("")]
    [InlineData("   ")]
    public void Render_WhenThePanelIsCappedAndTheEnglishCannotBeASearch_HasNoLinkToAllRows(string sourceText)
    {
        // A blank search would open the whole list, and the list's search box drops line breaks.
        StubLoad(BuildDetail(sourceText: sourceText, translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement capped = component.Find(".same-source-capped");
        capped.TextContent.ShouldContain("Pokazano 1 z 60");
        capped.QuerySelectorAll("a").Length.ShouldBe(0);
    }

    [Fact]
    public void Render_WhenThePanelIsCappedAndThePolishDiffers_ShowsBothLinksWithTheirOwnTargets()
    {
        StubLoad(BuildDetail(sourceText: "Interrupted!", translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement capped = component.Find(".same-source-capped");
        capped.QuerySelector(".same-source-all")!.GetAttribute("href")
            .ShouldBe("/translations?page=1&search=Interrupted!&match=WholeText");
        capped.QuerySelector(".same-source-conflict-link")!.GetAttribute("href")
            .ShouldBe("/translations?page=1&search=Interrupted!&conflictsOnly=true");
        capped.TextContent.ShouldContain("na liście · Pokaż rozbieżne");
    }

    [Theory]
    [InlineData("Line one\nline two")]
    [InlineData("Line one\rline two")]
    [InlineData("")]
    [InlineData("   ")]
    public void Render_WhenThePanelIsCappedAndThePolishDiffersButTheEnglishCannotBeASearch_ShowsOnlyTheConflictLink(
        string sourceText)
    {
        StubLoad(BuildDetail(sourceText: sourceText, translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: true));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        IElement capped = component.Find(".same-source-capped");
        IHtmlCollection<IElement> links = capped.QuerySelectorAll("a");
        links.Length.ShouldBe(1);
        links[0].ClassList.ShouldContain("same-source-conflict-link");
        links[0].GetAttribute("href").ShouldBe("/translations?page=1&conflictsOnly=true");
        capped.TextContent.ShouldNotContain("·");
    }

    [Theory]
    [InlineData("  Interrupted!  ")]
    [InlineData("\tInterrupted!")]
    [InlineData("\u00A0Interrupted!")]
    public void Render_WhenThePanelIsCappedAndTheEnglishHasSpacesAtTheEdges_SearchesForTheTrimmedText(string sourceText)
    {
        StubLoad(BuildDetail(sourceText: sourceText, translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: false));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".same-source-all").GetAttribute("href")
            .ShouldBe("/translations?page=1&search=Interrupted!&match=WholeText");
    }

    [Fact]
    public void Render_BackLink_WithNoListStateInTheAddress_GoesToTheListPage()
    {
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));

        IRenderedComponent<EditorComponent> component = RenderEditor();

        component.Find(".head-actions a").GetAttribute("href").ShouldBe("/translations");
    }

    [Fact]
    public void Render_BackLink_CarriesTheListStateFromTheEditorsAddress()
    {
        // #1452: the way back shows the list the translator came from.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?{ListState}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".head-actions a").GetAttribute("href").ShouldBe($"/translations?{ListState}");
    }

    [Fact]
    public void Render_BackLink_KeepsASearchWithSpecialCharacters()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?search=a%2Bb%20%26%20%231%25%20%C5%9Ar%C3%B3dziemie");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".head-actions a").GetAttribute("href")
            .ShouldBe("/translations?search=a%2Bb%20%26%20%231%25%20%C5%9Ar%C3%B3dziemie");
    }

    [Fact]
    public void Render_BackLink_LeavesTheEditorsOwnFlagsOut()
    {
        // The list reads "approved" as a number, so the editor's flag must never ride back to it.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?search=Frodo&approved=true&saved=true");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".head-actions a").GetAttribute("href").ShouldBe("/translations?search=Frodo");
    }

    [Theory]
    [InlineData("search=//evil.example", "/translations?search=%2F%2Fevil.example")]
    [InlineData("search=https://evil.example", "/translations?search=https%3A%2F%2Fevil.example")]
    [InlineData("returnUrl=https://evil.example", "/translations")]
    [InlineData("page=https://evil.example&status=//evil.example", "/translations")]
    public void Render_BackLink_WithAnAddressInTheQuery_StillGoesToTheListPage(string editorQuery, string expectedHref)
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?{editorQuery}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".head-actions a").GetAttribute("href").ShouldBe(expectedHref);
    }

    [Fact]
    public void Render_BackLink_WhileTheRowIsStillLoading_AlreadyCarriesTheListState()
    {
        // The page renders once before the row arrives, and the back link is drawn outside the row.
        Guid id = Guid.NewGuid();
        TaskCompletionSource<ApiResult<TranslationDetailResponse>> pendingLoad = new();
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(pendingLoad.Task);
        Navigation().NavigateTo($"/editor/{id}?{ListState}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".loading-indicator").ShouldNotBeNull();
        component.Find(".head-actions a").GetAttribute("href").ShouldBe($"/translations?{ListState}");
    }

    [Fact]
    public async Task Save_WhenSucceeds_RedirectsWithTheListStateAndOnlyTheSavedFlag()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: true));
        _client
            .PutApiResultAsync<TranslationDetailResponse>(SaveHref, Arg.Any<object>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(BuildDetail("Hello.", "Cześć.", canEdit: true)));
        BunitNavigationManager navigation = Navigation();
        navigation.NavigateTo($"/editor/{id}?{ListState}&approved=true");
        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        await component.Find("form").SubmitAsync();

        navigation.Uri.ShouldEndWith($"/editor/{id}?{ListState}&saved=true");
    }

    [Fact]
    public void Render_OtherRowLink_CarriesTheListState()
    {
        // "Otwórz" is a detour from the same list, so its back link still shows that list.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        TranslationId otherId = TranslationId.Create(Guid.NewGuid());
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(otherId, 127768437, "Krzepki Topornik", TranslationStatus.Draft, "Gimli")],
            TotalCount: 1,
            HasConflictingTranslations: true));
        Navigation().NavigateTo($"/editor/{id}?{ListState}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find("section.same-source tbody td.col-actions a").GetAttribute("href")
            .ShouldBe($"/editor/{otherId.Value}?{ListState}");
    }

    [Fact]
    public void Render_OtherRowLink_FromAnEditorWithAPlace_CarriesNoPlace()
    {
        // The other row has no place in the list, so it gets no "Zapisz i następny" (Q2, #1490).
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        TranslationId otherId = TranslationId.Create(Guid.NewGuid());
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(otherId, 127768437, "Krzepki Topornik", TranslationStatus.Draft, "Gimli")],
            TotalCount: 1,
            HasConflictingTranslations: true));
        Navigation().NavigateTo($"/editor/{id}?{ListState}&place=azoxOjI");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find("section.same-source tbody td.col-actions a").GetAttribute("href")
            .ShouldBe($"/editor/{otherId.Value}?{ListState}");
    }

    [Fact]
    public void Render_FileIdInTheHeader_OpensTheTextsOfItsFileInANewTabWithoutTheListState()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?{ListState}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        IElement link = component.FindAll(".results-meta a").ShouldHaveSingleItem();
        link.TextContent.ShouldBe("620756992");
        link.GetAttribute("href").ShouldBe("/translations?search=620756992");
        link.GetAttribute("target").ShouldBe("_blank");
        link.GetAttribute("rel").ShouldBe("noopener");
    }

    [Fact]
    public void Render_FileIdOfAnotherRow_OpensTheTextsOfItsFileInANewTabWithoutTheListState()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Stout-axe[D]", translatedText: "Topór wojenny", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 127768437, "Krzepki Topornik", TranslationStatus.Draft, "Gimli")],
            TotalCount: 1,
            HasConflictingTranslations: true));
        Navigation().NavigateTo($"/editor/{id}?{ListState}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        IElement link = component.FindAll("section.same-source tbody td.col-num a").ShouldHaveSingleItem();
        link.TextContent.ShouldBe("620756996");
        link.GetAttribute("href").ShouldBe("/translations?search=620756996");
        link.GetAttribute("target").ShouldBe("_blank");
        link.GetAttribute("rel").ShouldBe("noopener");
    }

    [Fact]
    public void Render_ConflictListLink_StartsANewSearchInsteadOfKeepingTheListState()
    {
        // The ticket keeps this link as it is: it opens a new list, it is not the way back.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Interrupted!", translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: true));
        Navigation().NavigateTo($"/editor/{id}?{ListState}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".same-source-conflict-link").GetAttribute("href")
            .ShouldBe("/translations?page=1&search=Interrupted!&conflictsOnly=true");
    }

    [Fact]
    public void Render_AllRowsListLink_StartsANewSearchInsteadOfKeepingTheListState()
    {
        // A kept status filter would hide some of "all" the rows.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Interrupted!", translatedText: "Przerwano!", hasSameSourceText: true));
        StubSameSourceText(new SameSourceTextTranslationsResponse(
            [Other(TranslationId.Create(Guid.NewGuid()), 2, "Przerwano!", TranslationStatus.Draft, "Gimli")],
            TotalCount: 60,
            HasConflictingTranslations: false));
        Navigation().NavigateTo($"/editor/{id}?{ListState}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find(".same-source-all").GetAttribute("href")
            .ShouldBe("/translations?page=1&search=Interrupted!&match=WholeText");
    }

    [Fact]
    public void Render_WithAPlace_ShowsSaveAndNextAndNextBesideSaveAndCarriesTheShownText()
    {
        // A row opened from the list carries its place (#1490, #1585, spec 0018).
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?{ListState}&place=azoxOjI");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        IReadOnlyList<IElement> buttons = component.FindAll(".editor-actions button[type=submit]");
        buttons.Select(button => button.TextContent).ShouldBe(["Zapisz", "Zapisz i następny", "Następny"]);
        buttons[0].HasAttribute("name").ShouldBeFalse();
        buttons[1].GetAttribute("name").ShouldBe("SaveAction");
        buttons[1].GetAttribute("value").ShouldBe("next");
        buttons[2].GetAttribute("name").ShouldBe("SaveAction");
        buttons[2].GetAttribute("value").ShouldBe("skip");
        component.Find("input[name=ShownTextField]").GetAttribute("value").ShouldBe("Cześć.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("?" + ListState)]
    [InlineData("?place=%20")]
    public void Render_WithoutAPlace_ShowsOnlySave(string query)
    {
        // A pasted link, "Otwórz" and the note after an inline save have no place in a list (Q2).
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}{query}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.FindAll(".editor-actions button[type=submit]").Select(button => button.TextContent).ShouldBe(["Zapisz"]);
        component.FindAll("input[name=ShownTextField]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WithAPlaceOnARowTheCallerCannotSave_ShowsNoSaveForm()
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć.", canEdit: false));
        Navigation().NavigateTo($"/editor/{id}?place=azoxOjI");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.FindAll("button[name=SaveAction]").ShouldBeEmpty();
        component.FindAll("input[name=ShownTextField]").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Cześć.", "Cześć.")]
    [InlineData("\nCześć.", "\nCześć.")]
    [InlineData("\r\nCześć.", "\nCześć.")]
    public void Render_TheTextareaAndTheShownText_HoldTheSameTextAsTheStoredOne(string stored, string parsed)
    {
        // The browser's parser drops one line break after <textarea>, as AngleSharp's does, so the page writes
        // one first. It also reads CRLF as LF in both places, and a post sends both as CRLF again.
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: stored));
        Navigation().NavigateTo($"/editor/{id}?place=azoxOjI");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.Find("textarea#translated").TextContent.ShouldBe(parsed);
        component.Find("input[name=ShownTextField]").GetAttribute("value").ShouldBe(parsed);
    }

    [Theory]
    [InlineData("previousSaved=true", "Poprzednie tłumaczenie zapisano.")]
    [InlineData("nextFailed=true", "Nie udało się otworzyć następnego wiersza. Spróbuj jeszcze raz albo wróć do listy.")]
    public void Render_WithALineAfterSaveAndNext_ShowsIt(string flag, string line)
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?place=azoxOjI&{flag}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.FindAll(".status-message").Select(message => message.TextContent.Trim()).ShouldContain(line);
    }

    [Theory]
    [InlineData("previousSaved=true", "Poprzednie tłumaczenie zapisano.")]
    [InlineData("nextFailed=true", "Nie udało się otworzyć następnego wiersza. Spróbuj jeszcze raz albo wróć do listy.")]
    public void Render_WhenTheRowFailsToLoadAfterSaveAndNext_StillShowsItsLineAboveTheLoadError(string flag, string line)
    {
        // A good save never ends without a sign, also when the next row cannot load (#1122, spec 0018).
        Guid id = Guid.NewGuid();
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));
        Navigation().NavigateTo($"/editor/{id}?place=azoxOjI&{flag}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.FindAll(".status-message").Select(message => message.TextContent.Trim()).ShouldContain(line);
        component.Find(".error-message").TextContent.ShouldContain("Nie znaleziono.");
    }

    [Theory]
    [InlineData("previousSaved=yes&nextFailed=1")]
    [InlineData("previousSaved=false&nextFailed=false")]
    public void Render_WithAFlagThatIsNotTrue_ShowsTheEditorWithoutTheLine(string flags)
    {
        Guid id = Guid.NewGuid();
        StubLoad(BuildDetail(sourceText: "Hello.", translatedText: "Cześć."));
        Navigation().NavigateTo($"/editor/{id}?place=azoxOjI&{flags}");

        IRenderedComponent<EditorComponent> component = RenderEditor(id);

        component.FindAll("textarea#translated").Count.ShouldBe(1);
        component.FindAll(".status-message").ShouldBeEmpty();
    }

    private BunitNavigationManager Navigation() =>
        (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<EditorComponent> RenderEditor() =>
        RenderEditor(Guid.NewGuid());

    private IRenderedComponent<EditorComponent> RenderEditor(Guid id) =>
        Render<EditorComponent>(parameters => parameters.Add(component => component.Id, id));

    /// <summary>The page's load runs before the form handler, as it does for a real post.</summary>
    private IRenderedComponent<EditorComponent> RenderEditorOnAPost(Guid id)
    {
        DefaultHttpContext post = new();
        post.Request.Method = HttpMethods.Post;

        return Render<EditorComponent>(parameters => parameters
            .AddCascadingValue<HttpContext>(post)
            .Add(component => component.Id, id));
    }

    private void StubLoad(TranslationDetailResponse detail)
    {
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(detail));
    }

    /// <summary>Only the row's own href answers, so a rendered panel proves the editor followed it.</summary>
    private void StubSameSourceText(SameSourceTextTranslationsResponse response)
    {
        _client
            .GetApiResultAsync<SameSourceTextTranslationsResponse>(SameSourceTextHref, Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(response));
    }

    private void StubSameSourceTextFailure()
    {
        _client
            .GetApiResultAsync<SameSourceTextTranslationsResponse>(SameSourceTextHref, Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<SameSourceTextTranslationsResponse>(new() { Title = "Błąd serwera." }));
    }

    private static SameSourceTextItemResponse Other(
        TranslationId id,
        long gossipId,
        string polish,
        TranslationStatus status,
        string saver) =>
        new(id, 620756996, gossipId, polish, status, new TranslatorSummaryResponse(TranslatorId.Create(), saver));

    private static SameSourceTextItemResponse[] OtherRows(int count) =>
        Enumerable
            .Range(1, count)
            .Select(gossipId => Other(TranslationId.Create(Guid.NewGuid()), gossipId, "Przerwano!", TranslationStatus.Draft, "Gimli"))
            .ToArray();

    private static TranslationDetailResponse BuildDetail(
        string sourceText,
        string? translatedText,
        string? previousSourceText = null,
        bool canEdit = true,
        bool canApprove = false,
        bool hasSameSourceText = false)
    {
        List<LinkDto> links = [];
        if (canEdit)
        {
            links.Add(new LinkDto(SaveHref, Rels.Upsert, "PUT"));
        }

        if (hasSameSourceText)
        {
            links.Add(new LinkDto(SameSourceTextHref, Rels.SameSourceText, "GET"));
        }

        return new TranslationDetailResponse(
            TranslationId.Create(Guid.NewGuid()),
            FileId: 620756992,
            GossipId: 1002,
            SourceText: sourceText,
            ArgsOrder: null,
            ArgsId: null,
            TranslatedText: translatedText,
            PreviousSourceText: previousSourceText,
            Submitter: null,
            Approver: null,
            Status: TranslationStatus.Draft,
            CreatedAt: DateTimeOffset.UnixEpoch,
            UpdatedAt: RowUpdatedAt)
        {
            Links = links,

            // Approve sits on the proposal the reviewer sees (spec 0014, ADR-0040).
            WaitingProposal = translatedText is null
                ? null
                : Proposal(WaitingProposalId, translatedText, "Frodo", TranslationProposalOutcome.Waiting, canApprove)
        };
    }

    /// <summary>An approved row with nothing waiting: Bilbo wrote the text and Gandalf approved it.</summary>
    private static GlossaryTermResponse Term(string englishTerm, string polishTerm, string? note = null) =>
        new(GlossaryEntryId.Create(), englishTerm, polishTerm, note, OtherPolishForms: [], WarnsWhenMissing: true);

    private static TranslationDetailResponse ApprovedDetail() =>
        BuildDetail(sourceText: "Hello.", translatedText: "Cześć.") with
        {
            Status = TranslationStatus.Approved,
            Submitter = Translator("Bilbo"),
            Approver = Translator("Gandalf"),
            LiveProposal = Proposal(LiveProposalId, "Cześć.", "Bilbo", TranslationProposalOutcome.Approved, approvable: false),
            WaitingProposal = null
        };

    private static TranslatorSummaryResponse Translator(string displayName) =>
        new(TranslatorId.Create(), displayName);

    private static TranslationProposalResponse Proposal(
        Guid id,
        string text,
        string author,
        TranslationProposalOutcome outcome,
        bool approvable) =>
        new(
            TranslationProposalId.Create(id),
            text,
            new TranslatorSummaryResponse(TranslatorId.Create(), author),
            TranslationProposalOrigin.Save,
            CopiedFromProposalId: null,
            outcome,
            DateTimeOffset.UnixEpoch,
            DecidedBy: null,
            DecidedAt: null)
        {
            Links = approvable ? [new LinkDto(ApproveHref, Rels.Approve, "POST")] : []
        };
}

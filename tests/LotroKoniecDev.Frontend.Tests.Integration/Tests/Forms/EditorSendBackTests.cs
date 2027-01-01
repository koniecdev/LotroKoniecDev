using System.Net;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// The editor's send-back (#1345): what the reviewer's form sends and what the page says when nothing was sent
/// back, and how the page shows a text that was sent back to its author.
/// </summary>
public sealed partial class EditorSendBackTests : IClassFixture<ProductionFrontendFactory>
{
    private const string EnglishText = "High Elf";
    private const string WaitingText = "Wysoki elf";
    private const string LiveText = "Elf wysokiego rodu";
    private const string Reason = "Ustalony termin to „Elf wysokiego rodu”.";
    private const string UnsentReasonLabel = "Powód, którego nie wysłano";

    private static readonly TranslationId RowId = TranslationId.Create();
    private static readonly string EditorPath = $"/editor/{RowId.Value}";
    private static readonly TranslatorSummaryResponse Author = new(TranslatorId.Create(), "Bilbo");
    private static readonly TranslatorSummaryResponse Reviewer = new(TranslatorId.Create(), "Artur");
    private static readonly DateTimeOffset SentBackAt = new(2026, 12, 30, 13, 5, 0, TimeSpan.Zero);

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_AWaitingTextTheAccountMaySendBack_ShouldDrawTheFormThatNamesTheTextFirst()
    {
        // Arrange
        TranslationProposalResponse waiting = Waiting();

        // Act
        string page = await GetAsync(new SendBackTranslationSystem { Detail = Draft(waiting) });

        // Assert: Chromium gives a typed reason back on Back only for a form whose first two names are the same, and
        // the first one is always Blazor's.
        Match form = RejectForm().Match(page);
        form.Success.ShouldBeTrue();
        FieldName().Matches(form.Value).Take(2).Select(field => field.Groups["name"].Value)
            .ShouldBe(["_handler", $"seen-proposal-{waiting.Id.Value}"]);
        form.Value.ShouldContain($"name=\"RejectProposalIdField\" value=\"{waiting.Id.Value}\"");
        form.Value.ShouldContain("maxlength=\"1000\"");
        form.Value.ShouldContain("data-submit-once");
        page.ShouldContain("<details class=\"editor-reject\">");
    }

    [Fact]
    public async Task Get_AWaitingTextWithNoSendBackLink_ShouldDrawNoForm()
    {
        // Arrange: a translator, or the author of the text.
        TranslationProposalResponse own = Waiting() with { Links = [] };

        // Act
        string page = await GetAsync(new SendBackTranslationSystem { Detail = Draft(own) });

        // Assert
        page.ShouldContain(WaitingText);
        page.ShouldNotContain("Odeślij z powodem");
    }

    [Fact]
    public async Task Post_ShouldSendTheTextThePageShowedWithTheReasonAndRedirect()
    {
        // Arrange
        TranslationProposalResponse waiting = Waiting();
        SendBackTranslationSystem api = new() { Detail = Draft(waiting) };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, waiting.Id, Reason, $"{EditorPath}?page=2&status=Draft");

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorPath}?page=2&status=Draft&rejected=true");
        api.Rejects.ShouldHaveSingleItem().ShouldBe(new RejectTranslationProposalRequest(waiting.Id.Value, Reason));
    }

    [Theory]
    [InlineData("Linia 1\r\nLinia 2  ", "Linia 1\nLinia 2")]
    [InlineData("Dwa\u2028słowa", "Dwa słowa")]
    public async Task Post_ASecondClickWithTheSameReason_ShouldRedirectAsSentBackAndSendNothing(string typed, string stored)
    {
        // Arrange: the API stores the reason cleaned, and the browser posts it as typed.
        TranslationProposalResponse sentBack = SentBack(stored);
        SendBackTranslationSystem api = new() { Detail = SentBackRow(sentBack) };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, sentBack.Id, typed);

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorPath}?rejected=true");
        api.Rejects.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_ATextThatWasSentBackWithAnotherReason_ShouldSayThatTheFirstOneStaysAndShowTheTypedOne()
    {
        // Arrange
        TranslationProposalResponse sentBack = SentBack(Reason);
        SendBackTranslationSystem api = new() { Detail = SentBackRow(sentBack) };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, sentBack.Id, "Literówka");

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("Ten tekst odesłano już wcześniej, z powodem, który widać poniżej. Twojego powodu nie zapisano.");
        page.ShouldContain(Reason);
        UnsentReason().Match(page).Groups["reason"].Value.ShouldBe("Literówka");
        page.ShouldNotContain("Tekst odesłano z powodem.");
        api.Rejects.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_WhenTheRowOffersNoSendBackAnyMore_ShouldSendNothingAndShowTheTypedReason()
    {
        // Arrange: somebody approved the text after the page was opened.
        SendBackTranslationSystem api = new() { Detail = Row(TranslationStatus.Approved, LiveText) };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, TranslationProposalId.Create(), Reason);

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("W tym wierszu nie ma już tekstu, który możesz odesłać. Niczego nie odesłano.");
        UnsentReason().Match(page).Groups["reason"].Value.ShouldBe(Reason);
        api.Rejects.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n")]
    public async Task Post_WithNoReason_ShouldSendNothingAndOpenTheFormAgain(string reason)
    {
        // Arrange
        TranslationProposalResponse waiting = Waiting();
        SendBackTranslationSystem api = new() { Detail = Draft(waiting) };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, waiting.Id, reason);

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("Wpisz powód odesłania. Niczego nie odesłano.");
        page.ShouldContain("<details class=\"editor-reject\" open>");
        page.ShouldNotContain(UnsentReasonLabel);
        api.Rejects.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "TranslationProposal.OwnProposal", "To Twój własny tekst, więc musi go sprawdzić ktoś inny.")]
    [InlineData(HttpStatusCode.BadRequest, "TranslationProposalEntity.RejectionReason.LongerThanAllowed",
        "Powód odesłania może mieć najwyżej 1000 znaków. Niczego nie odesłano.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "TranslationEntity.CannotRejectRemoved",
        "Tego tekstu nie można odesłać, bo został usunięty z gry.")]
    public async Task Post_ThatTheApiRefusesWhileTheTextStillWaits_ShouldKeepTheReasonInTheForm(
        HttpStatusCode status, string code, string sentence)
    {
        // Arrange
        TranslationProposalResponse waiting = Waiting();
        SendBackTranslationSystem api = new()
        {
            Detail = Draft(waiting),
            RejectRefusal = OneCatalogEntryTranslationSystem.Refused(status, code)
        };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, waiting.Id, Reason);

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain(sentence);
        ReasonInTheForm(page).ShouldBe(Reason);
        page.ShouldContain("<details class=\"editor-reject\" open>");
        page.ShouldNotContain(UnsentReasonLabel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_ForATextThatANewerOneReplaced_ShouldNeverPutTheReasonIntoTheFormOfTheNewerOne(
        bool savedWhileThePostRan)
    {
        // Arrange
        TranslationProposalResponse older = Waiting();
        TranslationProposalResponse newer = Waiting() with { Text = "Elf z wysokiego rodu" };
        SendBackTranslationSystem api = new()
        {
            Detail = Draft(savedWhileThePostRan ? older : newer),
            DetailAfterTheReject = Draft(newer),
            RejectRefusal = OneCatalogEntryTranslationSystem.Refused(HttpStatusCode.Conflict, "TranslationEntity.StaleProposal")
        };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, older.Id, Reason);

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("Tego tekstu nie można już odesłać, bo zmienił się po wczytaniu strony.");
        page.ShouldContain("Elf z wysokiego rodu");
        RejectForm().Match(page).Value.ShouldContain($"name=\"RejectProposalIdField\" value=\"{newer.Id.Value}\"");
        ReasonInTheForm(page).ShouldBeEmpty();
        UnsentReason().Match(page).Groups["reason"].Value.ShouldBe(Reason);
    }

    [Fact]
    public async Task Post_WhileTheRowCannotLoad_ShouldKeepTheTextAndTheReasonInAFormToSendAgain()
    {
        // Arrange
        TranslationProposalId shown = TranslationProposalId.Create();

        // Act
        using HttpResponseMessage posted = await PostAsync(new SendBackTranslationSystem(), shown, Reason, $"{EditorPath}?rejected=true");

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain(SendBackTranslationSystem.ServiceUnavailableMessage);
        page.ShouldContain("Niczego nie odesłano. Wpisany powód jest poniżej.");
        RejectForm().Match(page).Value.ShouldContain($"name=\"RejectProposalIdField\" value=\"{shown.Value}\"");
        ReasonInTheForm(page).ShouldBe(Reason);
        page.ShouldNotContain("Tekst odesłano z powodem.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Get_AfterTheRedirect_ShouldConfirmTheSendBackAlsoWhenTheRowCannotLoad(bool rowLoads)
    {
        // Act
        string page = await GetAsync(
            new SendBackTranslationSystem { Detail = rowLoads ? SentBackRow(SentBack(Reason)) : null },
            $"{EditorPath}?rejected=true");

        // Assert
        page.ShouldContain("Tekst odesłano z powodem.");
    }

    [Fact]
    public async Task Get_ASentBackTextWithNothingInTheGame_ShouldShowTheReasonAndStartTheFieldWithTheText()
    {
        // Act
        string page = await GetAsync(
            new SendBackTranslationSystem { Detail = SentBackRow(SentBack(Reason)) },
            $"{EditorPath}?place=azo2MjA3NTY5OTI6MTAwNA");

        // Assert
        page.ShouldContain("Tekst odesłany do poprawy");
        page.ShouldContain("Odesłano 2026-12-30 14:05 czasu polskiego przez: Artur");
        page.ShouldContain(Reason);
        page.ShouldContain("Zapisane przez: Bilbo");
        PanelAside(page).ShouldBe("Odesłany do poprawy");
        Badges(page).ShouldBe(["Odrzucone"]);
        TranslationField().Match(page).Groups["text"].Value.ShouldBe(WaitingText);

        // „Zapisz i następny” compares the field with this text, so an untouched field only moves on.
        page.ShouldContain($"name=\"ShownTextField\" value=\"{WaitingText}\"");
    }

    [Fact]
    public async Task Get_ASentBackCorrectionOfATextInTheGame_ShouldShowBothTextsAndNameNoApproverForTheField()
    {
        // Arrange
        TranslationDetailResponse detail = Row(TranslationStatus.Approved, LiveText) with
        {
            Approver = Reviewer,
            RejectedProposal = SentBack(Reason)
        };

        // Act
        string page = await GetAsync(new SendBackTranslationSystem { Detail = detail });

        // Assert
        page.ShouldContain("Tekst w grze");
        page.ShouldContain(LiveText);
        Badges(page).ShouldBe(["Zatwierdzone", "Poprawka odrzucona"]);
        PanelAside(page).ShouldBe("Odesłany do poprawy");
        TranslationField().Match(page).Groups["text"].Value.ShouldBe(WaitingText);
        Regex.Count(page, "Zatwierdzone przez: Artur").ShouldBe(1);
    }

    [Fact]
    public async Task Get_ANeedsReviewRowWithASentBackCorrection_ShouldNameTheOldTextOnItsApproveButton()
    {
        // Act
        string page = await GetAsync(new SendBackTranslationSystem { Detail = NeedsReviewWithASentBackCorrection() });

        // Assert: a plain „Zatwierdź” would stand under the text that was sent back.
        page.ShouldContain("Zatwierdź ponownie stary tekst");
        page.ShouldNotContain(">Zatwierdź</button>");
        Badges(page).ShouldBe(["Do ponownego sprawdzenia", "Poprawka odrzucona"]);
    }

    [Fact]
    public async Task Post_ApproveOfAnOldTextWithWrongMarkersUnderASentBackOne_ShouldSayWhichTextIsInTheField()
    {
        // Arrange: „fix it and save” alone would point at the old text, and the field holds the other one (#1524).
        TranslationDetailResponse detail = NeedsReviewWithASentBackCorrection();
        SendBackTranslationSystem api = new() { Detail = detail, RefusesTheApproveForItsMarkers = true };

        // Act
        using HttpResponseMessage posted = await PostFormAsync(api, EditorPath, new Dictionary<string, string>
        {
            ["_handler"] = "approve-translation",
            ["ProposalIdField"] = detail.LiveProposal!.Id.Value.ToString(),
            ["UpdatedAtField"] = "2026-12-30T13:05:00.0000000+00:00"
        });

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("Nie można ponownie zatwierdzić starego tekstu, bo ma inną liczbę znaczników");
        page.ShouldContain("W polu jest odesłany tekst. Popraw go i zapisz.");
    }

    public EditorSendBackTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<form method="post" class="editor-reject-form".*?</form>""", RegexOptions.Singleline)]
    private static partial Regex RejectForm();

    [GeneratedRegex("""<(?:input|textarea)[^>]*\bname="(?<name>[^"]+)["]""")]
    private static partial Regex FieldName();

    [GeneratedRegex("""<textarea id="reject-reason"[^>]*>(?<reason>.*?)</textarea>""", RegexOptions.Singleline)]
    private static partial Regex ReasonField();

    [GeneratedRegex("""<textarea id="unsent-reason"[^>]*readonly[^>]*>(?<reason>.*?)</textarea>""", RegexOptions.Singleline)]
    private static partial Regex UnsentReason();

    [GeneratedRegex("""<textarea id="translated"[^>]*>\n?(?<text>.*?)</textarea>""", RegexOptions.Singleline)]
    private static partial Regex TranslationField();

    [GeneratedRegex("""<h2>Tłumaczenie polskie</h2>\s*<span class="panel-aside">(?<aside>[^<]*)</span>""")]
    private static partial Regex PanelAsideText();

    [GeneratedRegex("""<div class="results-meta">.*?</div>""", RegexOptions.Singleline)]
    private static partial Regex MetaLine();

    [GeneratedRegex("""<span class="badge[^"]*">\s*<span class="dot"></span>(?<label>[^<]*)</span>""")]
    private static partial Regex Badge();

    private static string ReasonInTheForm(string page) => ReasonField().Match(page).Groups["reason"].Value;

    private static string PanelAside(string page) => PanelAsideText().Match(page).Groups["aside"].Value;

    private static string[] Badges(string page) =>
        [.. Badge().Matches(MetaLine().Match(page).Value).Select(badge => badge.Groups["label"].Value.Trim())];

    private static TranslationProposalResponse Waiting() =>
        new(TranslationProposalId.Create(), WaitingText, Author, TranslationProposalOrigin.Save, null,
            TranslationProposalOutcome.Waiting, SentBackAt.AddHours(-1), null, null)
        {
            Links = [SendBackTranslationSystem.RejectLink]
        };

    private static TranslationProposalResponse SentBack(string reason) =>
        Waiting() with
        {
            Outcome = TranslationProposalOutcome.Rejected,
            DecidedBy = Reviewer,
            DecidedAt = SentBackAt,
            RejectionReason = reason,
            Links = []
        };

    private static TranslationDetailResponse Row(TranslationStatus status, string? translatedText) =>
        new(RowId, SendBackTranslationSystem.FileId, 1, EnglishText, null, null, translatedText, null,
            translatedText is null ? null : Author, null, status, SentBackAt.AddDays(-1), SentBackAt)
        {
            TranslatedTextETag = "\"abc\"",
            LiveProposal = status is TranslationStatus.Draft || translatedText is null
                ? null
                : Waiting() with { Text = translatedText, Outcome = TranslationProposalOutcome.Approved, Links = [] },
            Links = [new LinkDto("https://tms.staging.invalid/advertised/save", Rels.Upsert, "PUT")]
        };

    private static TranslationDetailResponse Draft(TranslationProposalResponse waiting) =>
        Row(TranslationStatus.Draft, waiting.Text) with { WaitingProposal = waiting };

    private static TranslationDetailResponse SentBackRow(TranslationProposalResponse sentBack) =>
        Row(TranslationStatus.Untranslated, translatedText: null) with { RejectedProposal = sentBack };

    private static TranslationDetailResponse NeedsReviewWithASentBackCorrection()
    {
        TranslationDetailResponse row = Row(TranslationStatus.NeedsReview, LiveText);

        return row with
        {
            LiveProposal = row.LiveProposal! with
            {
                Links = [SendBackTranslationSystem.ApproveLink]
            },
            RejectedProposal = SentBack(Reason)
        };
    }

    private async Task<string> GetAsync(SendBackTranslationSystem api, string? address = null)
    {
        using WebApplicationFactory<Program> host = api.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        using HttpResponseMessage response = await browser.GetAsync(address ?? EditorPath);

        return await PageOfAsync(response);
    }

    private Task<HttpResponseMessage> PostAsync(
        SendBackTranslationSystem api, TranslationProposalId shown, string reason, string? address = null) =>
        PostFormAsync(api, address ?? EditorPath, new Dictionary<string, string>
        {
            ["_handler"] = "reject-translation",
            [$"seen-proposal-{shown.Value}"] = string.Empty,
            ["RejectProposalIdField"] = shown.Value.ToString(),
            ["ReasonField"] = reason
        });

    private async Task<HttpResponseMessage> PostFormAsync(
        SendBackTranslationSystem api, string address, Dictionary<string, string> fields)
    {
        using WebApplicationFactory<Program> host = api.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        fields["__RequestVerificationToken"] = await browser.ReadAntiforgeryTokenAsync("/terms");
        HttpResponseMessage response = await browser.SendAsync(
            new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(fields) });
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private static async Task<string> PageOfAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }
}

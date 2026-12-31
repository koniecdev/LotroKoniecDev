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
/// The approve of a whole catalog entry as a browser posts it (#370). bUnit binds no posted form, so what a tick
/// sends and which ticks come back shows only here. Each test opens the page first and posts the fields it drew.
/// </summary>
public sealed partial class CatalogEntryFormPostTests : IClassFixture<ProductionFrontendFactory>
{
    private const string PagePath = OneCatalogEntryTranslationSystem.PagePath;
    private const string NothingApproved = "Nie zatwierdzono żadnego tłumaczenia.";
    private const string LostTicks = "Teksty odznaczone, bo zmieniły się po otwarciu strony:";
    private const string ServiceUnavailableMessage = "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.";

    /// <summary>With microseconds, which the field must keep.</summary>
    private static readonly DateTimeOffset ChangedAt = new DateTimeOffset(2026, 12, 30, 9, 15, 7, TimeSpan.Zero).AddTicks(1234560);

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_ForTheAdmin_DrawsABoxPerTextAndTicksNone()
    {
        // Arrange
        TranslationListItemResponse draft = Row();
        TranslationListItemResponse recheck = Row(status: TranslationStatus.NeedsReview);
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [draft, recheck] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(PagePath);

        // Assert
        string page = await ReadPageAsync(response);
        Box().Matches(page).Select(box => Guid.Parse(box.Groups["row"].Value)).ShouldBe([draft.Id.Value, recheck.Id.Value]);
        TickedRowsIn(page).ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_WithMoreTicksThanOneRequestTakes_SendsThemInPartsWithWhatThePageShowedAndRedirects()
    {
        // Arrange
        TranslationListItemResponse[] rows = [.. Enumerable.Range(0, 150).Select(number => Row(ChangedAt.AddSeconds(number)))];
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = rows,
            ApproveAnswer = request => OneCatalogEntryTranslationSystem.Approved(request.Items.Count - 1, skipped: 1)
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve(rows));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{PagePath}?approved=148&skipped=2");
        translationSystem.Approves.Select(request => request.Items.Count).ShouldBe([100, 50]);
        translationSystem.Approves.SelectMany(request => request.Items).ShouldBe(
            rows.Select(row => new BulkApproveTranslationItem(row.Id.Value, row.ProposalToApprove!.Id.Value, row.UpdatedAt)),
            ignoreOrder: true);
    }

    [Fact]
    public async Task Post_FromAFilteredCatalogList_KeepsTheListAndDropsTheOldNotes()
    {
        // Arrange
        const string listState = "category=Shire&search=Bird&page=3";
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [row] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        using HttpRequestMessage approve = form.Approve([row]);
        approve.RequestUri = new Uri($"{PagePath}?{listState}&lastText=saved", UriKind.Relative);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(approve);

        // Assert
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{PagePath}?{listState}&approved=1&skipped=0");
    }

    [Fact]
    public async Task Post_WithTheNoteOfTheLastTextInItsAddress_ShowsNoOldNote()
    {
        // Arrange: a hand-made post, since the page's own form posts to an address with no note.
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [Row()] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        using HttpRequestMessage approve = form.Approve([]);
        approve.RequestUri = new Uri($"{PagePath}?lastText=saved", UriKind.Relative);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(approve);

        // Assert
        (await ReadPageAsync(posted)).ShouldNotContain("To był ostatni tekst");
    }

    [Fact]
    public async Task Post_WhenATickedTextChangedAfterThePageWasDrawn_SendsTheProposalAndTheTimeThePageShowed()
    {
        // Arrange: another person saves a newer text while the admin reads the page. Only the posted values tell the
        // API what the admin saw, so they are never filled from the fresh entry (spec 0014).
        TranslationListItemResponse shown = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = [shown],
            ApproveAnswer = request => OneCatalogEntryTranslationSystem.Approved(0, skipped: request.Items.Count)
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.Rows = [SavedAgain(shown)];

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([shown]));

        // Assert
        translationSystem.Approves.ShouldHaveSingleItem().Items.ShouldHaveSingleItem()
            .ShouldBe(new BulkApproveTranslationItem(shown.Id.Value, shown.ProposalToApprove!.Id.Value, shown.UpdatedAt));
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{PagePath}?approved=0&skipped=1");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a time")]
    public async Task Post_WithATickWithoutAReadableChangeTime_ShowsTheApisRefusal(string? changeTime)
    {
        // Arrange: a hand-made post. The page sends what it has, and the API refuses an empty time (400).
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = [row],
            ApproveAnswer = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser) with
        {
            ChangeTimes = changeTime is null ? [] : [KeyValuePair.Create($"ShownChangeTimes[{row.Id.Value}]", changeTime)]
        };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadPageAsync(posted)).ShouldContain("status-message status-error");
        translationSystem.Approves.ShouldHaveSingleItem().Items.ShouldHaveSingleItem().UpdatedAt.ShouldBe(default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a guid")]
    public async Task Post_WithATickWithoutAReadableProposal_SendsNoneAndShowsTheApisRefusal(string proposal)
    {
        // Arrange: a hand-made post. The page never fills in the proposal the row has now.
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = [row],
            ApproveAnswer = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser) with
        {
            Boxes = new Dictionary<Guid, string> { [row.Id.Value] = proposal }
        };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadPageAsync(posted)).ShouldContain("status-message status-error");
        translationSystem.Approves.ShouldHaveSingleItem().Items.ShouldHaveSingleItem().ProposalId.ShouldBe(Guid.Empty);
    }

    [Fact]
    public async Task Post_TickReady_TicksTheReadyTextsNextToTheHandTicksAndApprovesNothing()
    {
        // Arrange
        TranslationListItemResponse draft = Row();
        TranslationListItemResponse correction = Row(status: TranslationStatus.Approved);
        TranslationListItemResponse tickedRecheck = Row(status: TranslationStatus.NeedsReview);
        TranslationListItemResponse otherRecheck = Row(status: TranslationStatus.NeedsReview);
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [draft, correction, tickedRecheck, otherRecheck] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.TickReady(tickedRecheck));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await ReadPageAsync(posted);
        TickedRowsIn(page).ShouldBe([draft.Id.Value, correction.Id.Value, tickedRecheck.Id.Value], ignoreOrder: true);
        page.ShouldContain("Zaznaczone teksty: 3. Odznacz te, których nie chcesz zatwierdzić, i kliknij „Zatwierdź zaznaczone”.");
        page.ShouldNotContain("status-warning");
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_TickReady_WithNoHandTick_LeavesATextToCheckAgainUnticked()
    {
        // Arrange: a browser sends no box at all when none is ticked.
        TranslationListItemResponse draft = Row();
        TranslationListItemResponse recheck = Row(status: TranslationStatus.NeedsReview);
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [draft, recheck] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.TickReady());

        // Assert
        TickedRowsIn(await ReadPageAsync(posted)).ShouldBe([draft.Id.Value]);
    }

    [Fact]
    public async Task Post_TickReady_LeavesATextThatChangedAfterThePageWasDrawnUnticked()
    {
        // Arrange: another person saves two texts while the admin reads the page. One of them has a hand tick.
        TranslationListItemResponse unchanged = Row();
        TranslationListItemResponse changed = Row();
        TranslationListItemResponse changedWithATick = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [unchanged, changed, changedWithATick] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.Rows = [unchanged, SavedAgain(changed), SavedAgain(changedWithATick)];

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.TickReady(changedWithATick));

        // Assert
        TickedRowsIn(await ReadPageAsync(posted)).ShouldBe([unchanged.Id.Value]);
    }

    [Fact]
    public async Task Post_TickReady_WhenATextWithAHandTickChanged_SaysThatItLostItsTick()
    {
        // Arrange: two texts to check again have a hand tick, and another person saves one of them. A ready text with
        // no hand tick changed too, but the admin loses nothing there.
        TranslationListItemResponse ready = Row();
        TranslationListItemResponse readyChanged = Row();
        TranslationListItemResponse ticked = Row(status: TranslationStatus.NeedsReview);
        TranslationListItemResponse tickedChanged = Row(status: TranslationStatus.NeedsReview);
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [ready, readyChanged, ticked, tickedChanged] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.Rows = [ready, SavedAgain(readyChanged), ticked, SavedAgain(tickedChanged)];

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.TickReady(ticked, tickedChanged));

        // Assert
        string page = await ReadPageAsync(posted);
        page.ShouldContain("Zaznaczone teksty: 2.");
        page.ShouldContain($"{LostTicks} 1.");
    }

    [Fact]
    public async Task Post_TickReady_WhenEveryTextChanged_SaysWhyNothingIsTicked()
    {
        // Arrange
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [row] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.Rows = [SavedAgain(row)];

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.TickReady());

        // Assert
        string page = await ReadPageAsync(posted);
        TickedRowsIn(page).ShouldBeEmpty();
        page.ShouldContain("Nie zaznaczono żadnego tekstu. Gotowe teksty zmieniły się albo zostały zatwierdzone po otwarciu strony.");
        page.ShouldNotContain("Zaznaczone teksty:");
        page.ShouldNotContain(LostTicks);
    }

    [Fact]
    public async Task Post_WhenALaterPartFails_ShowsTheErrorTheCountsBeforeItAndTheTicksThatStillHold()
    {
        // Arrange: the first part is approved, and then the API is down. Meanwhile one unsent text changed.
        TranslationListItemResponse[] rows = [.. Enumerable.Range(0, 103).Select(_ => Row())];
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = rows };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        List<Guid> unsent = [];
        translationSystem.ApproveAnswer = request =>
        {
            if (translationSystem.Approves.Count > 1)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            HashSet<Guid> approved = [.. request.Items.Select(item => item.Id)];
            unsent = [.. rows.Select(row => row.Id.Value).Where(id => !approved.Contains(id))];
            translationSystem.Rows =
                [.. rows.Select(row => approved.Contains(row.Id.Value) ? ApprovedNow(row) : row.Id.Value == unsent[0] ? SavedAgain(row) : row)];
            return OneCatalogEntryTranslationSystem.Approved(98, skipped: 2);
        };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve(rows));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await ReadPageAsync(posted);
        page.ShouldContain("status-message status-error");
        page.ShouldContain("Zanim wystąpił błąd, zatwierdzono 98 tłumaczeń. Pominięto 2.");
        unsent.Count.ShouldBe(3);
        TickedRowsIn(page).ShouldBe(unsent.Skip(1), ignoreOrder: true);
    }

    [Fact]
    public async Task Post_WhenTheFirstPartFails_ShowsTheErrorWithNoCounts()
    {
        // Arrange
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = [row],
            ApproveAnswer = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        string page = await ReadPageAsync(posted);
        page.ShouldContain("status-message status-error");
        page.ShouldNotContain("Zanim wystąpił błąd");
        TickedRowsIn(page).ShouldBe([row.Id.Value]);
    }

    [Fact]
    public async Task Post_WhenTheApproveFails_LeavesATextTheReaderDidNotTickUnticked()
    {
        // Arrange
        TranslationListItemResponse ticked = Row();
        TranslationListItemResponse notTicked = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = [ticked, notTicked],
            ApproveAnswer = _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([ticked]));

        // Assert: a second press must send only what the reader chose.
        TickedRowsIn(await ReadPageAsync(posted)).ShouldBe([ticked.Id.Value]);
    }

    [Fact]
    public async Task Post_WhenTheApproveFailsAndATickedTextChanged_SaysThatItLostItsTick()
    {
        // Arrange
        TranslationListItemResponse row = Row();
        TranslationListItemResponse changed = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [row, changed] };
        translationSystem.ApproveAnswer = _ =>
        {
            translationSystem.Rows = [row, SavedAgain(changed)];
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row, changed]));

        // Assert
        (await ReadPageAsync(posted)).ShouldContain($"{LostTicks} 1.");
    }

    [Fact]
    public async Task Post_WhenAnotherWriteHitsTheApprove_AsksToCheckTheTicksAndNotToRefresh()
    {
        // Arrange: a refresh would send this form again, and the entry on the page is already a fresh one.
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = [row],
            ApproveAnswer = _ => OneCatalogEntryTranslationSystem.Refused(HttpStatusCode.Conflict, "Db.ConcurrencyConflict")
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        string page = await ReadPageAsync(posted);
        page.ShouldContain("Ktoś zmienił w tej chwili jeden z tekstów, więc zatwierdzanie zostało przerwane.");
        page.ShouldContain("Sprawdź zaznaczone teksty i kliknij „Zatwierdź zaznaczone” jeszcze raz.");
        page.ShouldNotContain("Odśwież stronę");
        page.ShouldNotContain(LostTicks);
    }

    [Fact]
    public async Task Post_WhenAnotherWriteHitsTheApproveAndTheReloadFails_NamesNoTicksToCheck()
    {
        // Arrange: with no table on the page there are no ticks to look at.
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [row] };
        translationSystem.ApproveAnswer = _ =>
        {
            translationSystem.EntryRefusal = HttpStatusCode.ServiceUnavailable;
            return OneCatalogEntryTranslationSystem.Refused(HttpStatusCode.Conflict, "Db.ConcurrencyConflict");
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        string page = await ReadPageAsync(posted);
        page.ShouldContain("Ktoś zmienił w tej chwili jeden z tekstów, więc zatwierdzanie zostało przerwane.");
        page.ShouldNotContain("Sprawdź zaznaczone teksty");
    }

    [Fact]
    public async Task Post_WhenThePartAndTheReloadFail_ShowsBothErrorsAndTheCounts()
    {
        // Arrange
        TranslationListItemResponse[] rows = [.. Enumerable.Range(0, 101).Select(_ => Row())];
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = rows };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.ApproveAnswer = request =>
        {
            if (request.Items.Count > 1)
            {
                return OneCatalogEntryTranslationSystem.Approved(100, skipped: 0);
            }

            translationSystem.EntryRefusal = HttpStatusCode.ServiceUnavailable;
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve(rows));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await ReadPageAsync(posted);
        page.ShouldContain("status-message status-error");
        page.ShouldContain("Zanim wystąpił błąd, zatwierdzono 100 tłumaczeń.");
        page.ShouldContain(ServiceUnavailableMessage);
        page.ShouldNotContain("<table");
    }

    [Fact]
    public async Task Post_ASecondTime_WhenEverythingIsApproved_SaysThatTheTextWasSkipped()
    {
        // Arrange: a double click. The API skips a row that is already approved.
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new()
        {
            Rows = [row],
            ApproveAnswer = request => OneCatalogEntryTranslationSystem.Approved(0, skipped: request.Items.Count)
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.Rows = [ApprovedNow(row)];

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{PagePath}?approved=0&skipped=1");
    }

    [Fact]
    public async Task Post_TickReady_WhenEverythingIsApproved_StillGetsAnAnswer()
    {
        // Arrange
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [row] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.Rows = [ApprovedNow(row)];

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.TickReady());

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadPageAsync(posted)).ShouldContain("Nie zaznaczono żadnego tekstu.");
    }

    [Fact]
    public async Task Post_WhenTheAccountMayNoLongerApprove_ShowsTheEntryAndSaysThatNothingWasApproved()
    {
        // Arrange
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [row] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.OffersTheApprove = false;

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await ReadPageAsync(posted);
        page.ShouldContain($"{NothingApproved} Serwer nie pozwala teraz temu kontu zatwierdzać tekstów. Zaloguj się ponownie i spróbuj jeszcze raz.");
        page.ShouldContain("<h1>The Bird and Baby</h1>");
        page.ShouldNotContain("type=\"checkbox\"");
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_NamingAFormThePageNeverHas_WhenTheAccountMayNotApprove_StillGetsTheBadRequest()
    {
        // Arrange: the entry loads with no approve form, so only the stand-in for our own form is there.
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [Row()], OffersTheApprove = false };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        using HttpRequestMessage post = new(HttpMethod.Post, PagePath)
        {
            Content = new FormUrlEncodedContent(
            [
                KeyValuePair.Create("_handler", "approve-entryx"),
                KeyValuePair.Create("__RequestVerificationToken", antiforgeryToken)
            ])
        };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(post);

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Tego wpisu nie ma już w katalogu.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, ServiceUnavailableMessage)]
    public async Task Post_WhenTheEntryNoLongerLoads_SaysWhyAndThatNothingWasApproved(HttpStatusCode refusal, string reason)
    {
        // Arrange: an import dropped the entry, or the API is down.
        TranslationListItemResponse row = Row();
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [row] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.EntryRefusal = refusal;

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.Approve([row]));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await ReadPageAsync(posted);
        page.ShouldContain(reason);
        page.ShouldContain(NothingApproved);
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Tego wpisu nie ma już w katalogu.")]
    [InlineData(HttpStatusCode.ServiceUnavailable, ServiceUnavailableMessage)]
    public async Task Post_TickReady_WhenTheEntryNoLongerLoads_SaysOnlyWhy(HttpStatusCode refusal, string reason)
    {
        // Arrange: „Zaznacz gotowe” approves nothing, so it does not say that nothing was approved.
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [Row()] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.EntryRefusal = refusal;

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(form.TickReady());

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await ReadPageAsync(posted);
        page.ShouldContain(reason);
        page.ShouldNotContain(NothingApproved);
    }

    [Fact]
    public async Task Post_ToAnAddressWithTheCountsOfAnOlderApprove_DoesNotShowThemAgain()
    {
        // Arrange: „Zaznacz gotowe” has no note of its own while the entry does not load, so an old one would show.
        using OneCatalogEntryTranslationSystem translationSystem = new() { Rows = [Row()] };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        EntryForm form = await OpenFormAsync(browser);
        translationSystem.EntryRefusal = HttpStatusCode.ServiceUnavailable;
        using HttpRequestMessage post = form.TickReady();
        post.RequestUri = new Uri($"{PagePath}?approved=3&skipped=0", UriKind.Relative);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(post);

        // Assert
        string page = await ReadPageAsync(posted);
        page.ShouldContain(ServiceUnavailableMessage);
        page.ShouldNotContain("Zatwierdzono 3 tłumaczenia.");
    }

    public CatalogEntryFormPostTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private static async Task<EntryForm> OpenFormAsync(CookieJarBrowser browser)
    {
        using HttpResponseMessage response = await browser.GetAsync(PagePath);
        string page = await ReadPageAsync(response);

        return new EntryForm(
            CookieJarBrowser.AntiforgeryTokenIn(page) ?? throw new InvalidOperationException("The page has no form."),
            [.. ChangeTimeField().Matches(page).Select(field => KeyValuePair.Create(field.Groups["name"].Value, field.Groups["value"].Value))],
            Box().Matches(page).ToDictionary(box => Guid.Parse(box.Groups["row"].Value), box => box.Groups["proposal"].Value));
    }

    private static async Task<string> ReadPageAsync(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static Guid[] TickedRowsIn(string page) =>
        [.. Box().Matches(page).Where(box => box.Value.Contains(" checked", StringComparison.Ordinal)).Select(box => Guid.Parse(box.Groups["row"].Value))];

    private static TranslationListItemResponse Row(DateTimeOffset? changedAt = null, TranslationStatus status = TranslationStatus.Draft) =>
        new(TranslationId.Create(), 620756992, 1, "Welcome!", "Witaj!", status, Submitter: null, changedAt ?? ChangedAt)
        {
            ProposalToApprove = Proposal("Witaj!")
        };

    private static TranslationListItemResponse SavedAgain(TranslationListItemResponse row) =>
        row with { UpdatedAt = row.UpdatedAt.AddMinutes(1), ProposalToApprove = Proposal("Witajcie!") };

    private static TranslationListItemResponse ApprovedNow(TranslationListItemResponse row) =>
        row with { UpdatedAt = row.UpdatedAt.AddMinutes(1), Status = TranslationStatus.Approved, ProposalToApprove = null };

    private static TranslationProposalSummaryResponse Proposal(string text) =>
        new(TranslationProposalId.Create(), text, new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"), TranslationProposalOutcome.Waiting)
        {
            Links = [new LinkDto("https://tms.staging.invalid/advertised/row/approve", Rels.Approve, "POST")]
        };

    [GeneratedRegex("""<input type="checkbox" name="TickedProposals\[(?<row>[^\]]+)\]" value="(?<proposal>[^"]+)"[^>]*>""")]
    private static partial Regex Box();

    [GeneratedRegex("""<input type="hidden" name="(?<name>ShownChangeTimes\[[^\]]+\])" value="(?<value>[^"]+)""")]
    private static partial Regex ChangeTimeField();

    /// <summary>The fields the page drew. A browser sends the hidden ones always and a box only when it is ticked.</summary>
    private sealed record EntryForm(
        string AntiforgeryToken,
        IReadOnlyList<KeyValuePair<string, string>> ChangeTimes,
        IReadOnlyDictionary<Guid, string> Boxes)
    {
        public HttpRequestMessage Approve(IEnumerable<TranslationListItemResponse> ticked) => Post(ticked, action: []);

        public HttpRequestMessage TickReady(params TranslationListItemResponse[] ticked) =>
            Post(ticked, [KeyValuePair.Create("ApproveAction", "tick-ready")]);

        private HttpRequestMessage Post(
            IEnumerable<TranslationListItemResponse> ticked,
            IReadOnlyList<KeyValuePair<string, string>> action) =>
            new(HttpMethod.Post, PagePath)
            {
                Content = new FormUrlEncodedContent(
                [
                    KeyValuePair.Create("_handler", "approve-entry"),
                    KeyValuePair.Create("__RequestVerificationToken", AntiforgeryToken),
                    .. action,
                    .. ChangeTimes,
                    .. ticked.Select(row => KeyValuePair.Create($"TickedProposals[{row.Id.Value}]", Boxes[row.Id.Value]))
                ])
            };
    }
}

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// #1493: a row's own save form on the translation list, posted as a browser posts it. The list page is
/// streamed, so the answer starts before a slow save ends: the redirect comes as a streamed template that
/// blazor.web.js follows, and a refused save arrives as a streamed update of the page. The post reads its
/// row first, so a text with slips or a missing glossary term stops before the save, and „Zapisz mimo to”
/// saves it (#1571, spec 0024). bUnit binds no form.
/// </summary>
public sealed partial class TranslationListInlineSaveTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string AboveId = "0192a000-0000-7000-8000-0000000000aa";
    private const int FileId = 620756992;
    private const long GossipId = 1002;

    /// <summary>The English of every listed row, and of the posted row unless a test gives it another one.</summary>
    private const string ListedSourceText = "Hello, <--DO_NOT_TOUCH!-->!";

    private const string StopLine = "Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.";
    private const string DoubleSpaceSlip = "W tłumaczeniu są co najmniej dwie spacje z rzędu, a w angielskim nie ma.";

    private const string MissingTermWarning =
        "W angielskim jest termin „Shirriff”, a w tłumaczeniu brakuje ustalonego „Szeryf”.";

    /// <summary>Every list field away from its default, in the order the list writes them (#1452).</summary>
    private const string ListState = "page=2&search=Frodo%20%26%20Sam&match=WholeText&status=Draft&conflictsOnly=true&mine=true&pageSize=25";

    private const string AccessDeniedTitle = "<title>Brak dostępu — lotro-translator.pl</title>";
    private const string BadRequestTitle = "<title>Nieprawidłowe żądanie — lotro-translator.pl</title>";

    /// <summary>The ways a post comes with no live session, and the two places the Ajax mark can be.</summary>
    private const string EndedSession = "ended session";
    private const string NoCookie = "no cookie";
    private const string AjaxMarkInTheHeader = "header";
    private const string AjaxMarkInTheAddress = "address";

    /// <summary>The Polish text a 503 from an API turns into (ApiProblemCopy).</summary>
    private const string ServiceUnavailableMessage = "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.";

    /// <summary>The Polish text of a save on a removed row (ApiProblemCopy).</summary>
    private const string RemovedRowRefusal =
        "Tego tłumaczenia nie można edytować — odpowiadający mu tekst został usunięty z gry.";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private static readonly GlossaryTermResponse Shirriff = new(
        GlossaryEntryId.Create(), "Shirriff", "Szeryf", Note: null, OtherPolishForms: [], WarnsWhenMissing: true);

    private static readonly Uri ListHref = new($"{TmsOrigin}/advertised/translations");
    private static readonly Uri RowHref = new($"{ListHref.AbsoluteUri}/{RowId}");
    private static readonly Uri UpsertHref = new($"{RowHref.AbsoluteUri}/translated-text");

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Post_InlineSave_WhenTheSaveGoesThrough_RedirectsToTheSavedRowOfTheSameList()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));
        string page = await posted.Content.ReadAsStringAsync();
        using HttpResponseMessage redirect = await browser.GetAsync(StreamedRedirectTarget(page));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        page.ShouldNotContain("inline-recovery");
        redirect.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        redirect.Headers.Location.ShouldNotBeNull().OriginalString
            .ShouldEndWith($"/translations?{ListState}&savedRow={RowId}&savedAfter={AboveId}#saved-{RowId}");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, wędrowcze!")]);
        translationSystem.ListReads.ShouldBe(0);
    }

    [Fact]
    public async Task Post_InlineSave_WhenTheBrowserAsksForCompression_StreamsTheRedirectCompressed()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            CompressedPage.AskFor(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"), "br"));
        using StreamReader body = await CompressedPage.OpenAsync(posted, CancellationToken.None);
        using HttpResponseMessage redirect = await browser.GetAsync(StreamedRedirectTarget(await body.ReadToEndAsync()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        posted.Content.Headers.ContentEncoding.ShouldBe(["br"]);
        redirect.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"#saved-{RowId}");
    }

    [Fact]
    public async Task Post_InlineSave_WithSlips_SendsNoSaveAndStopsInTheOpenRowWithAWarning()
    {
        // Arrange: two spaces in a row, which the English of the row does not have.
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj,  wędrowcze!"));

        // Assert: a stop sends nothing, which only the stand-in API can show; it reads the list it draws.
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.RowReads.ShouldBe(1);
        translationSystem.ListReads.ShouldBe(1);
        Match row = RowCell().Match(frame);
        row.Success.ShouldBeTrue();
        string cell = row.Groups["cell"].Value;
        cell.ShouldContain("""<details class="inline-edit" open""");
        InlineTextarea().Match(cell).Groups["text"].Value.ShouldBe("Witaj,  wędrowcze!");
        WarningStop().Match(cell).Groups["line"].Value.ShouldBe(StopLine);
        cell.IndexOf(StopLine, StringComparison.Ordinal).ShouldBeLessThan(cell.IndexOf(DoubleSpaceSlip, StringComparison.Ordinal));
        SaveAnywayButton().IsMatch(cell).ShouldBeTrue();
        cell.ShouldNotContain("status-message status-error");
        SaveAnywayButton().Matches(frame).Count.ShouldBe(1);
        Regex.Count(frame, "slip-stop").ShouldBe(1);
        Regex.Count(frame, Regex.Escape($"value=\"inline-save-{RowId}\"")).ShouldBe(1);
        frame.ShouldNotContain("inline-recovery");
        frame.ShouldNotContain("row-saved");
    }

    [Fact]
    public async Task Post_InlineSave_AfterAStopAndAFix_SavesTheFixedTextOnce()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        using HttpResponseMessage stopped = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj,  wędrowcze!"));
        await stopped.Content.ReadAsStringAsync();

        // Act: "Zapisz" again, after the translator removed the second space.
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));
        string redirectedTo = await RedirectAfterThePostAsync(browser, posted);

        // Assert
        redirectedTo.ShouldContain($"savedRow={RowId}");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, wędrowcze!")]);
    }

    [Fact]
    public async Task Post_InlineSave_WithAnEmptyEnglish_ChecksTheTextAgainstTheRowAsItIsNow()
    {
        // Arrange: an empty English is valid game content. The list still shows the older English, so the slip
        // in the answer tells which of the two the check read.
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK, RowSourceText = string.Empty };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj!"));

        // Assert: the row's English has no end sign and the Polish has "!", so the save stops. The listed
        // English ends with "!" too, so against that one there would be no slip.
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        string cell = RowCell().Match(frame).Groups["cell"].Value;
        cell.ShouldContain(StopLine);
        cell.ShouldContain("Inny znak na końcu niż w angielskim: w angielskim brak znaku, w tłumaczeniu wykrzyknik (!).");
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.RowReads.ShouldBe(1);
    }

    [Fact]
    public async Task Post_InlineSave_WithoutTheAgreedPolishOfATerm_StopsOnceWithEveryWarning()
    {
        // Arrange: a missing term and two spaces in a row, so one stop must show both.
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK, RowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj,  stróżu!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        string cell = RowCell().Match(frame).Groups["cell"].Value;
        cell.ShouldContain(StopLine);
        cell.ShouldContain(DoubleSpaceSlip);
        cell.ShouldContain(MissingTermWarning);
        SaveAnywayButton().IsMatch(cell).ShouldBeTrue();
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.RowReads.ShouldBe(1);
    }

    [Fact]
    public async Task Post_InlineSave_WithTheAgreedPolishOfATerm_SavesAtOnceWithOneRowRead()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK, RowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, szeryfie!"));
        string redirectedTo = await RedirectAfterThePostAsync(browser, posted);

        // Assert
        redirectedTo.ShouldContain($"savedRow={RowId}");
        redirectedTo.ShouldNotContain("savedSlips");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, szeryfie!")]);
        translationSystem.RowReads.ShouldBe(1);
        translationSystem.ListReads.ShouldBe(0);
    }

    [Fact]
    public async Task Post_InlineSaveAnyway_WithoutTheAgreedPolishOfATerm_SavesAndTheNotePointsToTheEditor()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK, RowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSaveAnywayPost(antiforgeryToken, "Witaj, stróżu!"));
        string redirectedTo = await RedirectAfterThePostAsync(browser, posted);
        using HttpResponseMessage redirected = await browser.GetAsync(new Uri(new Uri("https://localhost"), redirectedTo).PathAndQuery);

        // Assert
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, stróżu!")]);
        string page = WebUtility.HtmlDecode(await redirected.Content.ReadAsStringAsync());
        page.ShouldContain("Tłumaczenie zapisano.");
        page.ShouldContain("Edytor pokazuje uwagi do tego tekstu.");
        page.ShouldContain($"href=\"/editor/{RowId}?");
    }

    [Fact]
    public async Task Post_InlineSaveAnyway_WhenTheApiRefusesTheSave_ShowsTheMissingTermUnderTheError()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.BadRequest, RowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSaveAnywayPost(antiforgeryToken, "Witaj, stróżu!"));

        // Assert
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        string cell = RowCell().Match(frame).Groups["cell"].Value;
        cell.ShouldContain("status-message status-error");
        cell.ShouldContain(MissingTermWarning);
        cell.ShouldNotContain(StopLine);
    }

    [Fact]
    public async Task Post_InlineSave_WhenTheRowCannotBeRead_SendsNothingAndChecksTheListedEnglish()
    {
        // Arrange: with no row there is no save address and no glossary term (#1588).
        StubTranslationSystem translationSystem = new() { RowAnswer = HttpStatusCode.NotFound };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj,  wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        string cell = RowCell().Match(frame).Groups["cell"].Value;
        cell.ShouldContain("status-message status-error");
        cell.ShouldContain(DoubleSpaceSlip);
        cell.ShouldNotContain(StopLine);
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_InlineSaveAnyway_WithSlips_SavesTheTextAsTypedAndSaysSoInTheRedirect()
    {
        // Arrange: two spaces in a row, which the English does not have (#1489).
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSaveAnywayPost(antiforgeryToken, "Witaj,  wędrowcze."));
        using HttpResponseMessage redirect = await browser.GetAsync(StreamedRedirectTarget(await posted.Content.ReadAsStringAsync()));

        // Assert
        redirect.Headers.Location.ShouldNotBeNull().OriginalString
            .ShouldEndWith($"&savedRow={RowId}&savedAfter={AboveId}&savedSlips=true#saved-{RowId}");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj,  wędrowcze.")]);
        translationSystem.ListReads.ShouldBe(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Post_InlineSave_WithSlipsWhenTheRowLeftTheListOrItFailed_StopsInARecoveryForm(bool listLoads)
    {
        // Arrange: another save moved the row off this page, or the list is down (#1122).
        StubTranslationSystem translationSystem = new()
        {
            UpsertAnswer = HttpStatusCode.OK,
            ListHasTheRow = false,
            ListAnswer = listLoads ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj,  wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.RowReads.ShouldBe(1);
        frame.ShouldContain($"""<div class="inline-recovery" id="row-{RowId}">""");
        WarningStop().Match(frame).Groups["line"].Value.ShouldBe(StopLine);
        frame.ShouldContain(DoubleSpaceSlip);
        RecoveryTextarea().Match(frame).Groups["text"].Value.ShouldBe("Witaj,  wędrowcze!");
        SaveAnywayButton().IsMatch(frame).ShouldBeTrue();
        frame.ShouldNotContain("Zapisz ponownie");
        frame.ShouldNotContain("Tekstu nie zapisano.");
        frame.ShouldNotContain("status-message status-error");
        Regex.Count(frame, Regex.Escape($"value=\"inline-save-{RowId}\"")).ShouldBe(1);
    }

    [Fact]
    public async Task Post_InlineSave_WithSlipsWhenTheRowNoLongerOffersItsSave_ShowsTheRefusalAndTheSlipsUnderTheRow()
    {
        // Arrange: a row with no save link takes no „mimo to”, so there is no stop: the refusal says at once why
        // nothing was saved, as in the editor (#1588). The reloaded row draws no form, so all of it stands in a
        // recovery form right under the row.
        StubTranslationSystem translationSystem = new() { RowOffersItsSave = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj,  wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.RowReads.ShouldBe(1);
        Match noteUnderTheRow = RecoveryUnderTheRow().Match(frame);
        noteUnderTheRow.Success.ShouldBeTrue();
        noteUnderTheRow.Value.ShouldContain(RemovedRowRefusal);
        noteUnderTheRow.Value.ShouldNotContain(StopLine);
        Regex.Count(noteUnderTheRow.Value, Regex.Escape(DoubleSpaceSlip)).ShouldBe(1);
        SaveAnywayButton().IsMatch(frame).ShouldBeFalse();
        Regex.Count(frame, Regex.Escape($"value=\"inline-save-{RowId}\"")).ShouldBe(1);
    }

    [Fact]
    public async Task Post_InlineSave_WithoutTheAgreedPolishWhenTheRowNoLongerOffersItsSave_ShowsTheMissingTermUnderTheRow()
    {
        // Arrange: the list's row has no glossary terms, so only the row read on the post knows the term.
        StubTranslationSystem translationSystem = new() { RowOffersItsSave = false, RowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, stróżu!"));

        // Assert
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        Match noteUnderTheRow = RecoveryUnderTheRow().Match(frame);
        noteUnderTheRow.Success.ShouldBeTrue();
        noteUnderTheRow.Value.ShouldContain(RemovedRowRefusal);
        noteUnderTheRow.Value.ShouldContain(MissingTermWarning);
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_InlineSaveAnyway_WhenTheApiRefusesTheSave_ShowsTheErrorTheTypedTextAndItsSlipsInTheOpenRow()
    {
        // Arrange: the English has one placeholder and the typed Polish has none, and two spaces in a row.
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.BadRequest };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSaveAnywayPost(antiforgeryToken, "Witaj,  wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        Match row = RowCell().Match(frame);
        row.Success.ShouldBeTrue();
        string cell = row.Groups["cell"].Value;
        cell.ShouldContain("""<details class="inline-edit" open""");
        InlineTextarea().Match(cell).Groups["text"].Value.ShouldBe("Witaj,  wędrowcze!");
        cell.ShouldContain("Tłumaczenie musi mieć tyle samo znaczników <--DO_NOT_TOUCH!--> co tekst angielski.");
        cell.ShouldContain(DoubleSpaceSlip);
        cell.ShouldNotContain(StopLine);
        SaveAnywayButton().IsMatch(cell).ShouldBeFalse();
        Regex.Count(frame, Regex.Escape($"value=\"inline-save-{RowId}\"")).ShouldBe(1);
        frame.ShouldNotContain("inline-recovery");
        translationSystem.ListReads.ShouldBe(1);
    }

    [Fact]
    public async Task Post_InlineSave_WhenTheSaveIsRefusedAndTheRowLeftTheList_KeepsTheTextInARecoveryForm()
    {
        // Arrange: another translator's save moved the row off this page before the post.
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.Conflict, ListHasTheRow = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        frame.ShouldContain($"""<div class="inline-recovery" id="row-{RowId}">""");
        frame.ShouldContain("Operacja jest w konflikcie z aktualnym stanem danych.");
        RecoveryTextarea().Match(frame).Groups["text"].Value.ShouldBe("Witaj, wędrowcze!");
        frame.ShouldContain($"name=\"InlineFileId\" value=\"{FileId}\"");
        frame.ShouldContain($"name=\"InlineGossipId\" value=\"{GossipId}\"");
        frame.ShouldContain($"name=\"InlineSavedAfter\" value=\"{AboveId}\"");
        frame.ShouldContain($"action=\"/translations?{ListState}#row-{RowId}\"");
        Regex.Count(frame, Regex.Escape($"value=\"inline-save-{RowId}\"")).ShouldBe(1);
    }

    [Fact]
    public async Task Post_InlineSave_WhenTheListCannotLoad_SavesAndTheRedirectedPageStillConfirmsTheSave()
    {
        // Arrange: #1122, the outage often lasts into the redirect.
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK, ListAnswer = HttpStatusCode.ServiceUnavailable };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));
        using HttpResponseMessage redirect = await browser.GetAsync(StreamedRedirectTarget(await posted.Content.ReadAsStringAsync()));
        Uri redirectedTo = redirect.Headers.Location
            ?? throw new InvalidOperationException($"The redirect answered {redirect.StatusCode} with no address.");

        // Act
        using HttpResponseMessage redirected = await browser.GetAsync(redirectedTo.PathAndQuery);

        // Assert
        redirected.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await redirected.Content.ReadAsStringAsync());
        page.ShouldContain("Tłumaczenie zapisano.");
        page.ShouldContain(ServiceUnavailableMessage);
        page.ShouldContain("Wyloguj");
        translationSystem.Upserts.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData($"inline-save-{RowId}")]
    [InlineData("bulk-approve")]
    public async Task Post_FromASessionThatHasEnded_SendsTheCallerToSignInAndBackToTheSameList(string formName)
    {
        // Arrange: the form was drawn for a signed-in user, and the session ended before it was sent, so its
        // antiforgery token no longer fits. The list takes a post only from a signed-in user, and that check
        // runs before the token check.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        browser.SetCookie(SignedInSession.CookieName, "ended");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost($"/translations?{ListState}", formName, antiforgeryToken, InlineFields("Witaj, wędrowcze.")));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Uri redirectedTo = new(new Uri("https://localhost"), posted.Headers.Location.ShouldNotBeNull());
        redirectedTo.AbsolutePath.ShouldBe("/auth/login");
        QueryHelpers.ParseQuery(redirectedTo.Query)["returnUrl"].ToString().ShouldBe($"/translations?{ListState}");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Hello, wanderer.", false)]
    [InlineData("Witaj,  wędrowcze.", true)]
    [InlineData("Witaj,\nwędrowcze.", true)]
    [InlineData("Witaj,\u00A0wędrowcze.", false)]
    public async Task Post_InlineSaveAnyway_OnAnApprovedRow_PostsTheSaveAndJudgesTheSlipsOfTheWaitingText(string typed, bool expectSlips)
    {
        // Arrange: the API answers a save on an approved row with the text in the game ("Hello, wanderer.",
        // which has no slip against this English) and the new waiting text (spec 0014). An unchanged save is
        // still a save (wiki Mechanizm-diff). „Zapisz mimo to” skips the check before the save, so every text
        // reaches the API, whose English differs from the one the list showed.
        StubTranslationSystem translationSystem = new() { SaveKeepsTheLiveText = "Hello, wanderer.", SavedSourceText = "Hello, wanderer." };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSaveAnywayPost(antiforgeryToken, typed));
        string redirectedTo = await RedirectAfterThePostAsync(browser, posted);

        // Assert
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest(typed)]);
        redirectedTo.ShouldContain($"savedRow={RowId}");
        redirectedTo.Contains("savedSlips=true", StringComparison.Ordinal).ShouldBe(expectSlips);
    }

    [Fact]
    public async Task Post_BulkApprove_SendsTheProposalsAndTimesTheListShowedWhateverTheFreshListHolds()
    {
        // Arrange: the fresh list holds other proposals and times than the page showed. Only the posted values
        // tell the API what the reviewer saw, so they must never be filled from the fresh list (spec 0014).
        StubTranslationSystem translationSystem = new() { ListOffersBulkApprove = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        Guid shownProposal = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5a1");
        DateTimeOffset shownAt = new(2026, 11, 28, 9, 15, 0, 456, TimeSpan.Zero);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            $"/translations?{ListState}",
            "bulk-approve",
            antiforgeryToken,
            new Dictionary<string, string>
            {
                [$"SelectedRows[{RowId}]"] = "true",
                [$"ProposalIds[{RowId}]"] = shownProposal.ToString(),
                [$"UpdatedAts[{RowId}]"] = shownAt.ToString("O", CultureInfo.InvariantCulture)
            }));
        string redirectedTo = await RedirectAfterThePostAsync(browser, posted);

        // Assert
        translationSystem.BulkApproves.ShouldHaveSingleItem().Items.ShouldHaveSingleItem()
            .ShouldBe(new BulkApproveTranslationItem(Guid.Parse(RowId), shownProposal, shownAt));
        redirectedTo.ShouldContain("approved=1");
        redirectedTo.ShouldContain("skipped=0");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("0193c4a1-2b3c-7d4e-8f50-61728394a5a1", "not a time")]
    public async Task Post_BulkApprove_WithATickedRowWithoutItsFields_ShowsTheApisRefusal(string? proposalId, string? updatedAt)
    {
        // Arrange: a hand-made post. The page sends what it has, and the API refuses an empty value (400).
        StubTranslationSystem translationSystem = new() { ListOffersBulkApprove = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        Dictionary<string, string> fields = new() { [$"SelectedRows[{RowId}]"] = "true" };
        if (proposalId is not null)
        {
            fields[$"ProposalIds[{RowId}]"] = proposalId;
        }

        if (updatedAt is not null)
        {
            fields[$"UpdatedAts[{RowId}]"] = updatedAt;
        }

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost($"/translations?{ListState}", "bulk-approve", antiforgeryToken, fields));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Każda pozycja potrzebuje wiersza, propozycji i czasu.");
        BulkApproveTranslationItem sent = translationSystem.BulkApproves.ShouldHaveSingleItem().Items.ShouldHaveSingleItem();
        (sent.ProposalId == Guid.Empty || sent.UpdatedAt == default).ShouldBeTrue();
    }

    [Fact]
    public async Task Post_BulkApproveFromAnEndedSession_ComesBackFromTheSignInWithNoOldNote()
    {
        // Arrange: the admin's list after an earlier approve and a save, as their redirects leave it.
        StubTranslationSystem translationSystem = new() { ListOffersBulkApprove = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        using HttpResponseMessage list = await browser.GetAsync(
            $"/translations?{ListState}&approved=1&skipped=0&savedRow={RowId}&savedSlips=true");
        string page = await list.Content.ReadAsStringAsync();
        string formAction = WebUtility.HtmlDecode(BulkApproveFormAction().Match(page).Groups["action"].Value);
        string antiforgeryToken = WebUtility.HtmlDecode(AntiforgeryTokenField().Match(page).Groups["token"].Value);
        browser.SetCookie(SignedInSession.CookieName, "ended");

        // Act: the form is sent to the address it names, as a browser sends it.
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost(formAction, "bulk-approve", antiforgeryToken, new Dictionary<string, string> { [$"SelectedRows[{AboveId}]"] = "true" }));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Uri redirectedTo = new(new Uri("https://localhost"), posted.Headers.Location.ShouldNotBeNull());
        QueryHelpers.ParseQuery(redirectedTo.Query)["returnUrl"].ToString().ShouldBe($"/translations?{ListState}");
    }

    /// <summary>
    /// The cookie sign-in answers a request marked as Ajax with a 401 instead of a redirect, and the error page
    /// draws it as GET, so the post's form is never read (#1555).
    /// </summary>
    [Theory]
    [InlineData(EndedSession, AjaxMarkInTheHeader)]
    [InlineData(EndedSession, AjaxMarkInTheAddress)]
    [InlineData(NoCookie, AjaxMarkInTheHeader)]
    [InlineData(NoCookie, AjaxMarkInTheAddress)]
    public async Task Post_MarkedAsAjaxWithNoLiveSession_ShowsTheAccessDeniedPageWithStatus401(string caller, string mark)
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = caller == EndedSession ? SignedInSession.OpenBrowser(host) : new CookieJarBrowser(host);
        string antiforgeryToken = string.Empty;
        if (caller == EndedSession)
        {
            antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
            browser.SetCookie(SignedInSession.CookieName, "ended");
        }

        string address = mark == AjaxMarkInTheAddress
            ? $"/translations?{ListState}&X-Requested-With=XMLHttpRequest"
            : $"/translations?{ListState}";
        using HttpRequestMessage request = FormPost(address, $"inline-save-{RowId}", antiforgeryToken, InlineFields("Witaj, wędrowcze."));
        if (mark == AjaxMarkInTheHeader)
        {
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        }

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(request);

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await posted.Content.ReadAsStringAsync()).ShouldContain(AccessDeniedTitle);
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_TheList_LoadsTheCopyScriptFromOneDeferredFile()
    {
        // Arrange: the website's own script file for the copy buttons (#1683).
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync($"/translations?{ListState}");
        Match tag = CopyScriptTag().Matches(await response.Content.ReadAsStringAsync()).ShouldHaveSingleItem();
        using HttpResponseMessage script = await browser.GetAsync($"/{tag.Groups["src"].Value}");

        // Assert
        tag.Value.ShouldContain(" defer");
        script.StatusCode.ShouldBe(HttpStatusCode.OK);
        script.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("text/javascript");
        (await script.Content.ReadAsStringAsync()).ShouldContain("[data-copy-text]");
    }

    [Fact]
    public async Task Get_TheList_SendsNoInlineScriptAndNoInlineHandler()
    {
        // Arrange: the page's CSP blocks both, and only the browser's console would say so (#670, #1683).
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync($"/translations?{ListState}");

        // Assert
        string page = await response.Content.ReadAsStringAsync();
        page.ShouldContain("data-copy-text");
        InlineScriptOrHandler().Matches(page).Select(match => match.Value).ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_FromASignedInSessionWithATokenThatDoesNotFit_StillGetsTheBadRequest()
    {
        // Arrange: only a caller with no session is sent to sign in; a live session with a wrong token is a
        // broken post and gets the bad request page.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost($"/translations?{ListState}", $"inline-save-{RowId}", "not-a-token", InlineFields("Witaj, wędrowcze.")));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await posted.Content.ReadAsStringAsync()).ShouldContain(BadRequestTitle);
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_InlineSave_WhenTheApiIsDownForTheSaveAndTheList_KeepsTheTextNextToTheLoadError()
    {
        // Arrange: #1122 for the list's own form.
        StubTranslationSystem translationSystem = new()
        {
            UpsertAnswer = HttpStatusCode.ServiceUnavailable,
            ListAnswer = HttpStatusCode.ServiceUnavailable
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        frame.ShouldContain($"<div class=\"inline-recovery\" id=\"row-{RowId}\">");
        RecoveryTextarea().Match(frame).Groups["text"].Value.ShouldBe("Witaj, wędrowcze!");
        frame.ShouldContain("<div class=\"error-message\" role=\"alert\">");
        frame.ShouldContain(ServiceUnavailableMessage);
        frame.ShouldContain("Zapisz ponownie");
        ReadOnlyRecoveryTextarea().IsMatch(frame).ShouldBeFalse();
    }

    [Fact]
    public async Task Post_InlineSaveAnyway_WhenTheRowNoLongerOffersItsSave_SendsNothingAndShowsTheTextUnderTheRow()
    {
        // Arrange: the fresh row has no upsert link, so no save is sent (#1588) and the reloaded row draws no
        // form. The answer's address points at the row, so the text, the refusal and the slips must be under it.
        StubTranslationSystem translationSystem = new() { RowOffersItsSave = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSaveAnywayPost(antiforgeryToken, "Witaj,  wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        Match noteUnderTheRow = RecoveryUnderTheRow().Match(frame);
        noteUnderTheRow.Success.ShouldBeTrue();
        RecoveryTextarea().Match(noteUnderTheRow.Value).Groups["text"].Value.ShouldBe("Witaj,  wędrowcze!");
        noteUnderTheRow.Value.ShouldContain(DoubleSpaceSlip);
        noteUnderTheRow.Value.ShouldNotContain(StopLine);
        noteUnderTheRow.Value.ShouldContain(RemovedRowRefusal);
        noteUnderTheRow.Value.ShouldNotContain("Zapisz ponownie");
        Regex.Count(frame, Regex.Escape($"id=\"row-{RowId}\"")).ShouldBe(1);
        Regex.Count(frame, Regex.Escape($"value=\"inline-save-{RowId}\"")).ShouldBe(1);
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_InlineSave_WhenAnImportLeftTheRowNothingToTranslate_SaysSoAndOffersTheTextOnlyToCopy()
    {
        // Arrange: such a row has no save link and leaves the default list (#1421). A second save would get the
        // same refusal, so the page must not offer one.
        StubTranslationSystem translationSystem = new()
        {
            RowOffersItsSave = false,
            RowStatus = TranslationStatus.NothingToTranslate,
            ListHasTheRow = false
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        frame.ShouldContain("Tego wiersza nie można tłumaczyć — w tekście angielskim nie ma nic do przetłumaczenia.");
        frame.ShouldContain("Tekstu nie zapisano. Jest poniżej, więc możesz go skopiować.");
        frame.ShouldNotContain("zapisać ponownie");
        frame.ShouldNotContain("Zapisz ponownie");
        ReadOnlyRecoveryTextarea().IsMatch(frame).ShouldBeTrue();
        RecoveryTextarea().Match(frame).Groups["text"].Value.ShouldBe("Witaj, wędrowcze!");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_InlineSave_WhenThePostedRowCannotBeRead_SendsNoSaveAndKeepsTheTextNextToTheLoadError()
    {
        // Arrange: only the row offers its save address, so with no row there is nothing to send (#1588).
        StubTranslationSystem translationSystem = new() { RowAnswer = HttpStatusCode.ServiceUnavailable };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string frame = WebUtility.HtmlDecode(LastStreamedFrame(await posted.Content.ReadAsStringAsync()));
        RowCell().Match(frame).Groups["cell"].Value.ShouldContain(ServiceUnavailableMessage);
        frame.ShouldContain("Witaj, wędrowcze!");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_InlineSave_ForARowThatLeftTheList_SavesItThroughTheLinkOfItsOwnAddress()
    {
        // Arrange: the list is not read before a save, so the row is read at its own address (#1588).
        StubTranslationSystem translationSystem = new() { ListHasTheRow = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(InlineSavePost(antiforgeryToken, "Witaj, wędrowcze!"));
        string page = await posted.Content.ReadAsStringAsync();

        // Assert
        page.ShouldNotContain("inline-recovery");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, wędrowcze!")]);
        translationSystem.RowReads.ShouldBe(1);
        translationSystem.ListReads.ShouldBe(0);
    }

    [Fact]
    public async Task Post_FromAnAddressThatStillHasTheNoteOfASave_ShowsNoOldConfirmation()
    {
        // Arrange: the list's own forms post to an address with no note, but a hand-made post can still send the
        // note's fields (#1122).
        StubTranslationSystem translationSystem = new() { ListOffersBulkApprove = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act: the admin sends the bulk approve with nothing ticked.
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost($"/translations?savedRow={RowId}&savedAfter={AboveId}", "bulk-approve", antiforgeryToken, []));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Zaznacz co najmniej jeden wiersz do zatwierdzenia.");
        page.ShouldNotContain("Tłumaczenie zapisano.");
        page.ShouldNotContain("row-note");
        page.ShouldNotContain("row-saved");
    }

    [Fact]
    public async Task Post_FromAnAddressThatStillHasTheLastRowNote_ShowsNoOldNote()
    {
        // Arrange: "Zapisz i następny" ends on the list with this note (#1490); a hand-made post can still send it.
        StubTranslationSystem translationSystem = new() { ListOffersBulkApprove = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act: the admin sends the bulk approve with nothing ticked.
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost("/translations?lastRow=saved", "bulk-approve", antiforgeryToken, []));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Zaznacz co najmniej jeden wiersz do zatwierdzenia.");
        page.ShouldNotContain("To był ostatni wiersz tej listy.");
    }

    [Theory]
    [InlineData("InlineFileId", "abc")]
    [InlineData("InlineGossipId", "1e3")]
    public async Task Post_InlineSave_WithAKeyFieldThatIsNoNumber_StillSavesTheRowTheFormNames(string field, string value)
    {
        // Arrange: the key fields only label the recovery form; the form's name names the row (#1588).
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        Dictionary<string, string> fields = InlineFields("Witaj, wędrowcze!");
        fields[field] = value;

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost($"/translations?{ListState}", $"inline-save-{RowId}", antiforgeryToken, fields));

        // Assert
        (await posted.Content.ReadAsStringAsync()).ShouldNotContain("inline-recovery");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, wędrowcze!")]);
    }

    public TranslationListInlineSaveTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The tag with the file's fingerprint in its name, so a changed file is never read from an old cache.</summary>
    [GeneratedRegex("""<script\b[^>]*\bsrc="(?<src>js/copy-text\.[a-z0-9]+\.js)"[^>]*>""")]
    private static partial Regex CopyScriptTag();

    [GeneratedRegex("""<script\b(?![^>]*\bsrc=)[^>]*>|<[a-z][^>]*\son[a-z]+\s*=""", RegexOptions.IgnoreCase)]
    private static partial Regex InlineScriptOrHandler();

    /// <summary>The Polish cell of the posted row: from its row to the status cell after it.</summary>
    [GeneratedRegex($"""<tr id="row-{RowId}">.*?<td class="col-text">.*?</td>\s*<td class="col-text">(?<cell>.*?)</td>\s*<td class="col-status">""", RegexOptions.Singleline)]
    private static partial Regex RowCell();

    [GeneratedRegex("""<textarea id="inline-text-[^"]*"[^>]*>(?<text>[^<]*)</textarea>""")]
    private static partial Regex InlineTextarea();

    [GeneratedRegex("""<textarea id="inline-text-recovery"[^>]*>(?<text>[^<]*)</textarea>""")]
    private static partial Regex RecoveryTextarea();

    [GeneratedRegex("""<textarea id="inline-text-recovery"[^>]*\breadonly\b""")]
    private static partial Regex ReadOnlyRecoveryTextarea();

    [GeneratedRegex("""<button(?=[^>]*\bname="InlineSaveAction")(?=[^>]*\bvalue="anyway")[^>]*>Zapisz mimo to</button>""")]
    private static partial Regex SaveAnywayButton();

    /// <summary>The stop's line inside a warning box, never an error box (#1571).</summary>
    [GeneratedRegex("""<div class="status-message status-warning slip-stop" role="alert">\s*<p>(?<line>[^<]*)</p>""")]
    private static partial Regex WarningStop();

    /// <summary>The posted row, then right under it a note row with the recovery form.</summary>
    [GeneratedRegex($"""<tr id="row-{RowId}">.*?</tr>\s*<tr class="row-note">\s*<td[^>]*>\s*<div class="inline-recovery">.*?</tr>""", RegexOptions.Singleline)]
    private static partial Regex RecoveryUnderTheRow();

    [GeneratedRegex("""<form id="bulk-approve"[^>]*\baction="(?<action>[^"]*)""")]
    private static partial Regex BulkApproveFormAction();

    [GeneratedRegex("""<form id="bulk-approve".*?name="__RequestVerificationToken" value="(?<token>[^"]*)""", RegexOptions.Singleline)]
    private static partial Regex AntiforgeryTokenField();

    /// <summary>Blazor streams each later render of the page as the content of such a template.</summary>
    [GeneratedRegex("""<template blazor-component-id="[^"]*">(?<frame>.*?)</template>""", RegexOptions.Singleline)]
    private static partial Regex StreamedFrame();

    /// <summary>The redirect a streamed page writes once its response has started.</summary>
    [GeneratedRegex("""<template type="redirection" from="form-post">(?<target>[^<]+)</template>""")]
    private static partial Regex StreamedRedirect();

    /// <summary>The last streamed render of the page's content, after the save ended.</summary>
    private static string LastStreamedFrame(string page) =>
        StreamedFrame().Matches(page)
            .Select(frame => frame.Groups["frame"].Value)
            .LastOrDefault(frame => frame.Contains("content-wrap", StringComparison.Ordinal))
        ?? throw new InvalidOperationException("The page streamed no update of its content.");

    /// <summary>
    /// blazor.web.js would follow this address. It is relative to the site root, as the layout's base is.
    /// </summary>
    private static string StreamedRedirectTarget(string page) =>
        StreamedRedirect().Match(page) is { Success: true } redirect
            ? "/" + WebUtility.HtmlDecode(redirect.Groups["target"].Value)
            : throw new InvalidOperationException("The page wrote no streamed redirect.");

    /// <summary>A post's redirect: a plain one, or the streamed one when the page's answer had started.</summary>
    private static async Task<string> RedirectAfterThePostAsync(CookieJarBrowser browser, HttpResponseMessage posted)
    {
        if (posted.StatusCode == HttpStatusCode.Redirect)
        {
            return posted.Headers.Location.ShouldNotBeNull().OriginalString;
        }

        using HttpResponseMessage redirect = await browser.GetAsync(StreamedRedirectTarget(await posted.Content.ReadAsStringAsync()));
        return redirect.Headers.Location.ShouldNotBeNull().OriginalString;
    }

    private WebApplicationFactory<Program> CreateHost(StubTranslationSystem translationSystem) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = new UnreachableServer());
            services.AddHttpClient(TranslationSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => translationSystem);
            services.AddHttpClient(AuthSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new StubAuthSystem());
        }));

    private static HttpRequestMessage InlineSavePost(string antiforgeryToken, string text) =>
        FormPost($"/translations?{ListState}", $"inline-save-{RowId}", antiforgeryToken, InlineFields(text));

    /// <summary>A press of „Zapisz mimo to”, which skips the slip check (#1571).</summary>
    private static HttpRequestMessage InlineSaveAnywayPost(string antiforgeryToken, string text)
    {
        Dictionary<string, string> fields = InlineFields(text);
        fields["InlineSaveAction"] = "anyway";
        return FormPost($"/translations?{ListState}", $"inline-save-{RowId}", antiforgeryToken, fields);
    }

    /// <summary>The fields a row's form posts.</summary>
    private static Dictionary<string, string> InlineFields(string text) =>
        new()
        {
            ["InlineFileId"] = FileId.ToString(CultureInfo.InvariantCulture),
            ["InlineGossipId"] = GossipId.ToString(CultureInfo.InvariantCulture),
            ["InlineSavedAfter"] = AboveId,
            ["InlineText"] = text
        };

    private static HttpRequestMessage FormPost(
        string pathAndQuery,
        string formName,
        string antiforgeryToken,
        Dictionary<string, string> fields)
    {
        Dictionary<string, string> form = new(fields)
        {
            ["_handler"] = formName,
            ["__RequestVerificationToken"] = antiforgeryToken
        };

        return new HttpRequestMessage(HttpMethod.Post, pathAndQuery) { Content = new FormUrlEncodedContent(form) };
    }

    /// <summary>
    /// The service document, the list and the save. The save answers after a yield, as a real network call
    /// does, so the page's answer has started before the save ends.
    /// </summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<SaveTranslatedTextRequest> _upserts = new();
        private readonly ConcurrentQueue<BulkApproveTranslationsRequest> _bulkApproves = new();
        private int _listReads;
        private int _rowReads;

        public HttpStatusCode UpsertAnswer { get; init; } = HttpStatusCode.OK;

        public HttpStatusCode ListAnswer { get; init; } = HttpStatusCode.OK;

        public bool ListHasTheRow { get; init; } = true;

        public bool RowOffersItsSave { get; init; } = true;

        /// <summary>The status of the posted row when the save reads it.</summary>
        public TranslationStatus RowStatus { get; init; } = TranslationStatus.Draft;

        /// <summary>The English of the posted row; another one than the list's stands for an import in between.</summary>
        public string RowSourceText { get; init; } = ListedSourceText;

        /// <summary>The glossary terms of the posted row, in its own answer and in the save's (spec 0024).</summary>
        public IReadOnlyList<GlossaryTermResponse> RowTerms { get; init; } = [];

        /// <summary>The answer to the read of the posted row, which comes before its save (#1588).</summary>
        public HttpStatusCode RowAnswer { get; init; } = HttpStatusCode.OK;

        /// <summary>The admin's view: the page's bulk-approve link and an approvable proposal on each row.</summary>
        public bool ListOffersBulkApprove { get; init; }

        /// <summary>The save answers as the API does on an approved row: this text stays live, the saved one waits.</summary>
        public string? SaveKeepsTheLiveText { get; init; }

        /// <summary>The English of the save's answer; another one than the list's stands for an import in between.</summary>
        public string SavedSourceText { get; init; } = ListedSourceText;

        public IReadOnlyList<SaveTranslatedTextRequest> Upserts => [.. _upserts];

        public IReadOnlyList<BulkApproveTranslationsRequest> BulkApproves => [.. _bulkApproves];

        public int ListReads => _listReads;

        public int RowReads => _rowReads;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");
            await Task.Yield();

            if (uri.GetLeftPart(UriPartial.Path) == $"{TmsOrigin}/")
            {
                return StubAnswers.HateoasJson(new DiscoveryResponse("tms")
                {
                    Links =
                    [
                        new LinkDto(ListHref.AbsoluteUri, Rels.Translations, "GET"),

                        // The signed-in marker: without it the website takes the session for dead after this answer.
                        new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                    ]
                });
            }

            if (uri.GetLeftPart(UriPartial.Path) == ListHref.AbsoluteUri && request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref _listReads);
                return ListAnswer == HttpStatusCode.OK
                    ? StubAnswers.HateoasJson(ListPage())
                    : new HttpResponseMessage(ListAnswer);
            }

            if (uri == RowHref && request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref _rowReads);
                return RowAnswer == HttpStatusCode.OK
                    ? StubAnswers.HateoasJson(DetailRow())
                    : new HttpResponseMessage(RowAnswer);
            }

            if (uri == UpsertHref && request.Method == HttpMethod.Put && UpsertAnswer >= HttpStatusCode.InternalServerError)
            {
                // The client retries a 5xx with the same request, whose body this stub can read only once.
                return new HttpResponseMessage(UpsertAnswer);
            }

            if (uri == UpsertHref && request.Method == HttpMethod.Put)
            {
                SaveTranslatedTextRequest upsert = await request.Content.ShouldNotBeNull()
                    .ReadFromJsonAsync<SaveTranslatedTextRequest>(cancellationToken)
                    ?? throw new InvalidOperationException("An upsert with no body.");
                _upserts.Enqueue(upsert);
                return UpsertAnswer switch
                {
                    HttpStatusCode.OK => StubAnswers.HateoasJson(
                        SavedRow(upsert, SavedSourceText, SaveKeepsTheLiveText) with { GlossaryTerms = RowTerms }),
                    HttpStatusCode.BadRequest => PlaceholderRefusal(),
                    _ => new HttpResponseMessage(UpsertAnswer)
                };
            }

            if (uri.AbsoluteUri == $"{ListHref.AbsoluteUri}/approve" && request.Method == HttpMethod.Post)
            {
                BulkApproveTranslationsRequest bulk = await request.Content.ShouldNotBeNull()
                    .ReadFromJsonAsync<BulkApproveTranslationsRequest>(cancellationToken)
                    ?? throw new InvalidOperationException("A bulk approve with no body.");
                _bulkApproves.Enqueue(bulk);
                return bulk.Items.Any(item => item.ProposalId == Guid.Empty || item.UpdatedAt == default)
                    ? BulkItemRefusal()
                    : StubAnswers.HateoasJson(new BulkApproveTranslationsResponse(bulk.Items.Count, bulk.Items.Count, 0));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private PaginationResponse<TranslationListItemResponse> ListPage()
        {
            List<TranslationListItemResponse> rows = [ListRow(AboveId, GossipId - 1, offersItsSave: true)];
            if (ListHasTheRow)
            {
                rows.Add(ListRow(RowId, GossipId, RowOffersItsSave));
            }

            return new PaginationResponse<TranslationListItemResponse>
            {
                Items = rows,
                Page = 2,
                PageSize = 25,
                TotalCount = 25 + rows.Count,
                Links = ListOffersBulkApprove ? [new LinkDto($"{ListHref.AbsoluteUri}/approve", Rels.BulkApprove, "POST")] : []
            };
        }

        private TranslationListItemResponse ListRow(string id, long gossipId, bool offersItsSave)
        {
            List<LinkDto> links = [];
            if (offersItsSave)
            {
                links.Add(new LinkDto($"{ListHref.AbsoluteUri}/{id}/translated-text", Rels.Upsert, "PUT"));
            }

            return new TranslationListItemResponse(
                TranslationId.Create(Guid.Parse(id)),
                FileId,
                gossipId,
                ListedSourceText,
                TranslatedText: null,
                TranslationStatus.Draft,
                Submitter: null,
                UpdatedAt: DateTimeOffset.UnixEpoch)
            {
                Links = links,

                // The fresh values differ from the ones a test posts, so a test can tell which were sent.
                ProposalToApprove = ListOffersBulkApprove
                    ? new TranslationProposalSummaryResponse(
                        TranslationProposalId.Create(), "Fresh", new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"), TranslationProposalOutcome.Waiting)
                    {
                        Links = [new LinkDto($"{ListHref.AbsoluteUri}/{id}/approve", Rels.Approve, "POST")]
                    }
                    : null
            };
        }

        /// <summary>The posted row as its own address shows it, whether or not the list still holds it.</summary>
        private TranslationDetailResponse DetailRow() =>
            new(
                TranslationId.Create(Guid.Parse(RowId)),
                FileId,
                GossipId,
                RowSourceText,
                ArgsOrder: null,
                ArgsId: null,
                TranslatedText: null,
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                RowStatus,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: DateTimeOffset.UnixEpoch)
            {
                GlossaryTerms = RowTerms,
                Links = RowOffersItsSave ? [new LinkDto(UpsertHref.AbsoluteUri, Rels.Upsert, "PUT")] : []
            };

        private static TranslationDetailResponse SavedRow(SaveTranslatedTextRequest upsert, string sourceText, string? live) =>
            new(
                TranslationId.Create(Guid.Parse(RowId)),
                FileId,
                GossipId,
                sourceText,
                ArgsOrder: null,
                ArgsId: null,
                TranslatedText: live ?? upsert.TranslatedText,
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                live is null ? TranslationStatus.Draft : TranslationStatus.Approved,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: DateTimeOffset.UnixEpoch)
            {
                WaitingProposal = live is null
                    ? null
                    : new TranslationProposalResponse(
                        TranslationProposalId.Create(),
                        upsert.TranslatedText,
                        new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
                        TranslationProposalOrigin.Save,
                        CopiedFromProposalId: null,
                        TranslationProposalOutcome.Waiting,
                        DateTimeOffset.UnixEpoch,
                        DecidedBy: null,
                        DecidedAt: null)
            };

        /// <summary>The API's refusal of an item with an empty value (its validator), with a title of its own.</summary>
        private static HttpResponseMessage BulkItemRefusal()
        {
            ProblemDetails problem = new()
            {
                Status = (int)HttpStatusCode.BadRequest,
                Title = "Każda pozycja potrzebuje wiersza, propozycji i czasu."
            };
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(problem, mediaType: new MediaTypeHeaderValue("application/problem+json"))
            };
        }

        private static HttpResponseMessage PlaceholderRefusal()
        {
            ProblemDetails problem = new()
            {
                Status = (int)HttpStatusCode.BadRequest,
                Title = "Validation Error",
                Detail = "The Polish text has 0 placeholder(s) and the English has 1; they must match."
            };
            problem.Extensions["errorCode"] = "TranslationEntity.TranslatedText.PlaceholderCountMismatch";
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(problem, mediaType: new MediaTypeHeaderValue("application/problem+json"))
            };
        }
    }

    /// <summary>The auth API's service document, with no account links; nothing on this page needs more.</summary>
    private sealed class StubAuthSystem : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");

            HttpResponseMessage response = uri.GetLeftPart(UriPartial.Path) == $"{AuthOrigin}/"
                ? StubAnswers.HateoasJson(new AuthDiscoveryResponse("auth"))
                : new HttpResponseMessage(HttpStatusCode.NotFound);

            return Task.FromResult(response);
        }
    }
}

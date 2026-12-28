using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// The editor's „Zapisz we wszystkich identycznych (N)” (#1587, spec 0019) on a posted form, which bUnit
/// cannot bind: the slip stop it shares with „Zapisz” (#1571), both „mimo to” buttons, the href read from the
/// panel, the refusals and the lines after the redirect.
/// </summary>
public sealed partial class EditorFillIdenticalTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3402";
    private const int FileId = 620756997;
    private const long GossipId = 2001;
    private const string SourceText = "Hello.";
    private const string StoredText = "Cześć.";
    private const string CleanText = "Witaj.";

    /// <summary>Two spaces in a row, which the English does not have: one slip, with this message.</summary>
    private const string SlipText = "Witaj  świecie.";

    private const string SlipMessage = "W tłumaczeniu są co najmniej dwie spacje z rzędu, a w angielskim nie ma.";
    private const string StopLine = "Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.";
    private const string NotSavedLine = "Tekst nie jest jeszcze zapisany.";
    private const string NoRowToFillLine = "Nie ma już wierszy bez zatwierdzonego tłumaczenia z tym samym tekstem angielskim.";
    private const string UnknownLine = "Nie wiadomo, czy tekst zapisano. Panel niżej pokazuje wiersze po tej próbie.";
    private const string ListState = "page=2&search=spear&pageSize=25";
    private const string EditorAddress = $"/editor/{RowId}?{ListState}";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    /// <summary>A glossary term of the row's English, whose agreed Polish „Cześć.” and „Witaj.” do not have.</summary>
    private static readonly GlossaryTermResponse Shirriff = new(
        GlossaryEntryId.Create(), "Shirriff", "Szeryf", Note: null, OtherPolishForms: [], WarnsWhenMissing: true);

    private static readonly Uri UpsertHref = new($"{TmsOrigin}/advertised/upsert");
    private static readonly Uri RowHref = new($"{TmsOrigin}/advertised/translations/{RowId}");
    private static readonly Uri CollectionHref = new($"{TmsOrigin}/advertised/translations");
    private static readonly Uri PanelHref = new($"{TmsOrigin}/advertised/translations/{RowId}/twins");
    private static readonly Uri FillHref = new($"{TmsOrigin}/advertised/translations/{RowId}/fill-everywhere");

    private readonly ProductionFrontendFactory _factory;

    /// <summary>A timeout or a broken answer can come after the API committed the rows.</summary>
    public static TheoryData<Exception> FailuresAfterTheRequestLeft => new()
    {
        new TaskCanceledException("The answer did not come in time."),
        new HttpRequestException(HttpRequestError.ResponseEnded, "The connection closed before the answer.")
    };

    [Fact]
    public async Task Get_WithTheFillLinkOnThePanel_ShowsTheButtonWithThePanelsCount()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 1700 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        string page = await ReadPageAsync(browser, EditorAddress);

        // Assert
        FillButton().Match(page).Groups["label"].Value.ShouldBe("Zapisz we wszystkich identycznych (1700)");
        page.ShouldNotContain("Zapisz we wszystkich mimo to");
    }

    [Fact]
    public async Task Get_WithoutTheFillLink_ShowsNoFillButton()
    {
        // Arrange: no row to fill is left, so the API sends no link.
        StubTranslationSystem translationSystem = new() { RowsToFill = 0 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        string page = await ReadPageAsync(browser, EditorAddress);

        // Assert
        FillButton().IsMatch(page).ShouldBeFalse();
    }

    [Fact]
    public async Task Post_Fill_WithNoSlips_PostsToThePanelsHrefOnceAndRedirectsWithTheCount()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, FilledCount = 3, TranslationSaved = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{RowId}?{ListState}&saved=true&filled=3");
        translationSystem.Fills.ShouldBe([new FillIdenticalTranslationsRequest(CleanText)]);
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.PanelReads.ShouldBe(1);
    }

    [Fact]
    public async Task Post_Fill_WhenThisRowWasNotSaved_RedirectsWithTheCountOnly()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 2, FilledCount = 2, TranslationSaved = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, StoredText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?{ListState}&filled=2");
    }

    [Fact]
    public async Task Post_Fill_WithSlips_SendsNothingAndShowsTheStopAboveTheSlipsDrawnOnce()
    {
        // Arrange: the address still carries old confirmations, which a stop must not show.
        StubTranslationSystem translationSystem = new() { RowsToFill = 3 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FillPost(antiforgeryToken, SlipText, "fill", address: EditorAddress + "&saved=true&approved=true&filled=3"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
        page.IndexOf(StopLine, StringComparison.Ordinal).ShouldBeLessThan(page.IndexOf(SlipMessage, StringComparison.Ordinal));
        Regex.Count(page, Regex.Escape(SlipMessage)).ShouldBe(1);
        Regex.Count(page, Regex.Escape(StopLine)).ShouldBe(1);
        page.ShouldNotContain(NoRowToFillLine);
        Match saveAnyway = SaveAnywayButton().Match(page);
        Match fillAnyway = FillAnywayButton().Match(page);
        Match fill = FillButton().Match(page);
        saveAnyway.Success.ShouldBeTrue();
        fillAnyway.Success.ShouldBeTrue();
        fill.Success.ShouldBeTrue();
        saveAnyway.Index.ShouldBeLessThan(fillAnyway.Index);
        fillAnyway.Index.ShouldBeLessThan(fill.Index);
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(SlipText);
        page.ShouldNotContain("Tłumaczenie zapisano.");
        page.ShouldNotContain("Tłumaczenie zatwierdzono");
        page.ShouldNotContain("Ten sam tekst wpisano");
        translationSystem.PanelReads.ShouldBe(1);
    }

    [Fact]
    public async Task Post_Fill_WithSlipsInTheStoredTextWhileRowsToFillExist_StopsAndOffersMimoTo()
    {
        // Arrange: the normal use, from a row that is already translated, when its text has a slip. The
        // copy would carry the slip into the one row that does not hold it yet, so the owner's stop applies.
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, RowsWithOtherText = 1, StoredTranslatedText = SlipText };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(StopLine);
        page.ShouldNotContain(NoRowToFillLine);
        FillAnywayButton().IsMatch(page).ShouldBeTrue();
        SaveAnywayButton().IsMatch(page).ShouldBeFalse();
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Fill_WithSlipsInTheStoredTextWhenEveryRowAlreadyHoldsIt_WritesNothingAndSaysSo()
    {
        // Arrange: a second press after „Zapisz we wszystkich mimo to”. The drafts keep the fill link, but
        // nothing would change, so "not saved yet" would be false (#1648).
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, RowsWithOtherText = 0, StoredTranslatedText = SlipText };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?{ListState}&filled=0");
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Fill_WithSlipsInAChangedTextWhenEveryRowHoldsTheStoredText_StillStops()
    {
        // Arrange: the other rows hold this row's stored text, not the typed one, so the fill would change them.
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, RowsWithOtherText = 0 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(StopLine);
        FillAnywayButton().IsMatch(page).ShouldBeTrue();
        SaveAnywayButton().IsMatch(page).ShouldBeTrue();
        translationSystem.Fills.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Save_WithSlipsWhileRowsToFillExist_StopsWithBothMimoToButtonsBeforeTheFillButton()
    {
        // Arrange: „Zapisz” and the fill share one stop (spec 0019, "Duties for #1571").
        StubTranslationSystem translationSystem = new() { RowsToFill = 3 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, saveAction: null));

        // Assert: the panel is read once, after the stop, as after any post that stays (#1482).
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.PanelReads.ShouldBe(1);
        Regex.Count(page, Regex.Escape(StopLine)).ShouldBe(1);
        page.ShouldNotContain(NoRowToFillLine);
        Match saveAnyway = SaveAnywayButton().Match(page);
        Match fillAnyway = FillAnywayButton().Match(page);
        Match fill = FillButton().Match(page);
        saveAnyway.Success.ShouldBeTrue();
        fillAnyway.Success.ShouldBeTrue();
        saveAnyway.Index.ShouldBeLessThan(fillAnyway.Index);
        fillAnyway.Index.ShouldBeLessThan(fill.Index);
    }

    [Fact]
    public async Task Post_Save_WithSlipsWhenNoRowToFillIsLeft_StopsWithOnlyTheSaveMimoTo()
    {
        // Arrange: the most common stop: the panel loads, and no row to fill offers the fill. The fill's own
        // sentence about those rows does not belong on a stop of „Zapisz”.
        StubTranslationSystem translationSystem = new() { RowsToFill = 0 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, saveAction: null));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.PanelReads.ShouldBe(1);
        Regex.Count(page, Regex.Escape(StopLine)).ShouldBe(1);
        page.ShouldNotContain(NoRowToFillLine);
        SaveAnywayButton().IsMatch(page).ShouldBeTrue();
        FillAnywayButton().IsMatch(page).ShouldBeFalse();
        FillButton().IsMatch(page).ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Post_Fill_WithSlipsOnARowThatLostItsSaveLink_GetsTheRefusalWithNoStopAndNoMimoTo(bool offersPanel)
    {
        // Arrange: the game update removed the row after the page was shown, so it has no save link and its panel
        // no fill link (#1571). Its page draws no save row, so a stop could offer no „mimo to”. The press gets the
        // refusal of the plain save, with or without the panel (#1588, #1421), and nothing is sent.
        StubTranslationSystem translationSystem = new()
        {
            RowsToFill = 0,
            RowEditable = false,
            OffersPanel = offersPanel,
            UpsertAnswer = HttpStatusCode.UnprocessableEntity
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tego tłumaczenia nie można edytować — odpowiadający mu tekst został usunięty z gry.");
        page.ShouldNotContain("Tekst nie jest jeszcze zapisany.");
        page.ShouldNotContain("zapisz mimo to");
        page.ShouldNotContain(StopLine);
        page.ShouldContain("Ten wiersz jest tylko do odczytu.", Case.Sensitive);
        translationSystem.UpsertAttempts.ShouldBe(0);
        translationSystem.Fills.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Fill_WithoutTheAgreedPolishOfATerm_SendsNothingAndWarns()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, RowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, "Witaj.", "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("W angielskim jest termin „Shirriff”, a w tłumaczeniu brakuje ustalonego „Szeryf”.");
        FillAnywayButton().IsMatch(page).ShouldBeTrue();
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_FillAnyway_WithSlips_FillsTheTextAsItStands()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, FilledCount = 3, TranslationSaved = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill-anyway"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Fills.ShouldBe([new FillIdenticalTranslationsRequest(SlipText)]);
    }

    [Fact]
    public async Task Post_Fill_WithSlipsWhenThePanelHasNoLinkAnyMore_SaysNoRowToFillIsLeftAndOffersTheSaveMimoTo()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 0 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(StopLine);
        page.ShouldContain(NoRowToFillLine);
        page.ShouldNotContain("Ten wiersz zapiszesz przyciskiem");
        SaveAnywayButton().IsMatch(page).ShouldBeTrue();
        FillAnywayButton().IsMatch(page).ShouldBeFalse();
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Fill_WithAChangedTextWhenNoRowToFillIsLeft_SavesThisRowThroughThePlainSave()
    {
        // Arrange: the last row to fill was approved after the page was loaded. The ticket's rule: the row
        // itself is saved, and the line says that no such row was left.
        StubTranslationSystem translationSystem = new() { RowsToFill = 0 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{RowId}?{ListState}&saved=true&filled=0");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest(CleanText)]);
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.PanelReads.ShouldBe(1);
    }

    [Theory]
    [InlineData(StoredText)]
    [InlineData(StoredText + "\r\n")]
    [InlineData(StoredText + "\u0007")]
    public async Task Post_Fill_WithTheStoredTextWhenNoRowToFillIsLeft_WritesNothing(string typed)
    {
        // Arrange: a save of an unchanged text would turn an approved row into a draft. The save would drop
        // the line breaks at the end and the U+0007, so they do not count as a change.
        StubTranslationSystem translationSystem = new() { RowsToFill = 0 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, typed, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?{ListState}&filled=0");
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.Fills.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Fill_WithSlipsInTheStoredTextWhenNoRowToFillIsLeft_WritesNothingAndSaysSo()
    {
        // Arrange: nothing would be written, so the slip stop has nothing to stop, and „Zapisz” on an
        // unchanged text would only turn the row into a draft.
        StubTranslationSystem translationSystem = new() { RowsToFill = 0, StoredTranslatedText = SlipText };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?{ListState}&filled=0");
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.Fills.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Post_Fill_WhenNoRowToFillIsLeftAndThePlainSaveFails_KeepsTheTextAndSaysNothingWasSaved(HttpStatusCode answer)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 0, UpsertAnswer = answer };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(CleanText);
        page.ShouldContain("""<div class="status-message status-error" role="alert">""");
        page.ShouldNotContain("Tłumaczenie zapisano");
        page.ShouldNotContain("Ten sam tekst wpisano");
        translationSystem.UpsertAttempts.ShouldBeGreaterThanOrEqualTo(1);
        translationSystem.Fills.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(SlipText)]
    [InlineData(StoredText + " ")]
    public async Task Post_Fill_WithSlipsInAChangedTextWhenThePanelFails_SendsNothingAndOffersTheSaveMimoTo(string typed)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, PanelFails = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, typed, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(StopLine);
        page.ShouldContain("Nie udało się wczytać innych wierszy z tym samym tekstem angielskim.");
        page.ShouldNotContain(NoRowToFillLine);
        SaveAnywayButton().IsMatch(page).ShouldBeTrue();
        FillAnywayButton().IsMatch(page).ShouldBeFalse();
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Fill_WithTheStoredSlipTextWhenThePanelFails_SaysOnlyTheOtherRowsLackIt()
    {
        // Arrange: the text is this row's already, so "not saved yet" would be false. The fill never saves an
        // unchanged text (spec 0019), so the page offers no „Zapisz mimo to” either.
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, PanelFails = true, StoredTranslatedText = SlipText };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, SlipText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tekstu nie wpisano jeszcze w wiersze bez zatwierdzonego tłumaczenia.");
        page.ShouldNotContain(NotSavedLine);
        SaveAnywayButton().IsMatch(page).ShouldBeFalse();
        translationSystem.Fills.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Fill_OnARowThatLostItsPanelLink_SendsNothing()
    {
        // Arrange: without the panel there is no fill link to post to.
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, OffersPanel = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(NotSavedLine);
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(CleanText);
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.PanelReads.ShouldBe(0);
    }

    [Fact]
    public async Task Post_Fill_WhenThePanelFails_SavesNothingAndShowsThePanelsLine()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, PanelFails = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
        page.ShouldContain(NotSavedLine);
        page.ShouldContain("Nie udało się wczytać innych wierszy z tym samym tekstem angielskim.");
        page.ShouldNotContain(NoRowToFillLine);
    }

    [Fact]
    public async Task Post_Fill_WhenTheRowDoesNotLoad_SavesNothingAndKeepsTheTextInTheRecoveryForm()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, RowLoads = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Fills.ShouldBeEmpty();
        translationSystem.Upserts.ShouldBeEmpty();
        page.ShouldContain(NotSavedLine);
        page.ShouldContain("Gdy wiersz się wczyta, „Zapisz ponownie” zapisze tylko ten wiersz.");
        RecoveryTextarea().Match(page).Groups["text"].Value.ShouldBe(CleanText);
        FillButton().IsMatch(page).ShouldBeFalse();
    }

    [Theory]
    [InlineData(1, "Kopia do 1 wiersza nie mieści się w dziennym limicie zapisów.")]
    [InlineData(1700, "Kopia do 1700 wierszy nie mieści się w dziennym limicie zapisów.")]
    public async Task Post_Fill_RefusedByTheSaveLimit_ShowsTheCopySentenceAndKeepsTheText(int rowsToFill, string expected)
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            RowsToFill = rowsToFill,
            FillAnswer = HttpStatusCode.TooManyRequests,
            FillErrorCode = "Translations.SaveBudgetExhausted"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(expected + " Sam ten wiersz możesz zapisać przyciskiem „Zapisz”.");
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(CleanText);
        page.ShouldNotContain(UnknownLine);
    }

    [Fact]
    public async Task Post_Fill_RefusedByTheSaveLimitWhileSomeDraftsHoldThisRowsText_CountsEveryRowToFill()
    {
        // Arrange: three rows to fill, and two of them hold this row's stored text. The typed text is new, so the
        // copy would write all three.
        StubTranslationSystem translationSystem = new()
        {
            RowsToFill = 3,
            RowsWithOtherText = 1,
            FillAnswer = HttpStatusCode.TooManyRequests,
            FillErrorCode = "Translations.SaveBudgetExhausted"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Kopia do 3 wierszy nie mieści się w dziennym limicie zapisów.");
        FillButton().Match(page).Groups["label"].Value.ShouldBe("Zapisz we wszystkich identycznych (3)");
    }

    [Fact]
    public async Task Post_Fill_OfTheStoredTextRefusedByTheSaveLimit_CountsOnlyTheRowsThatHoldAnotherText()
    {
        // Arrange: 60 of the 65 rows already hold the text, so the copy would write only five.
        StubTranslationSystem translationSystem = new()
        {
            RowsToFill = 65,
            RowsWithOtherText = 5,
            FillAnswer = HttpStatusCode.TooManyRequests,
            FillErrorCode = "Translations.SaveBudgetExhausted"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, StoredText, "fill"));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Kopia do 5 wierszy nie mieści się w dziennym limicie zapisów.");
    }

    [Fact]
    public async Task Post_Fill_RefusedByTheOverwriteLimit_ShowsItsUsualSentence()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            RowsToFill = 3,
            FillAnswer = HttpStatusCode.TooManyRequests,
            FillErrorCode = "Translations.OverwriteBudgetExhausted"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Wykorzystano limit poprawek istniejących tłumaczeń.");
        page.ShouldNotContain("Kopia do");
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, false)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    public async Task Post_Fill_ThatFails_SaysTheOutcomeIsUnknownOnlyAfterAServerError(HttpStatusCode answer, bool unknown)
    {
        // Arrange: a server error can come after the commit; a refusal comes before any write.
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, FillAnswer = answer, FillErrorCode = "Some.Code" };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.Contains(UnknownLine, StringComparison.Ordinal).ShouldBe(unknown);
        FillButton().IsMatch(page).ShouldBe(!unknown);
        translationSystem.PanelReads.ShouldBe(unknown ? 2 : 1);
        translationSystem.Fills.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_Fill_WhenTheConnectionIsNeverMade_SaysNothingAboutAnUnknownOutcome()
    {
        // Arrange: the request never left, so nothing was written.
        StubTranslationSystem translationSystem = new()
        {
            RowsToFill = 3,
            FillException = new HttpRequestException(HttpRequestError.ConnectionError, "The connection was refused.")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldNotContain("Nie wiadomo, czy tekst zapisano.");
        page.ShouldContain("Nie udało się połączyć z serwerem.");
        translationSystem.FillAttempts.ShouldBe(1);
        translationSystem.PanelReads.ShouldBe(1);
    }

    [Theory]
    [MemberData(nameof(FailuresAfterTheRequestLeft))]
    public async Task Post_Fill_WhenTheAnswerIsLostAfterTheRequestLeft_SaysTheOutcomeIsUnknown(Exception failure)
    {
        // Arrange: a timeout or a broken answer can come after the API committed the rows.
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, FillException = failure };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(UnknownLine);
        FillButton().IsMatch(page).ShouldBeFalse();
        translationSystem.FillAttempts.ShouldBe(1);
        translationSystem.PanelReads.ShouldBe(2);
    }

    [Fact]
    public async Task Post_Fill_AfterAServerErrorWhenThePanelFailsToo_DoesNotPointAtThePanel()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            RowsToFill = 3,
            FillAnswer = HttpStatusCode.InternalServerError,
            PanelFailsAfterTheFirstRead = true
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FillPost(antiforgeryToken, CleanText, "fill"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Nie wiadomo, czy tekst zapisano.");
        page.ShouldNotContain("Panel niżej pokazuje");
        page.ShouldContain("Nie udało się wczytać innych wierszy z tym samym tekstem angielskim.");
    }

    [Theory]
    [InlineData("saved=true&filled=3", 0, "Tłumaczenie zapisano. Ten sam tekst wpisano też w 3 wierszach bez zatwierdzonego tłumaczenia z tym samym angielskim tekstem.")]
    [InlineData("saved=true&filled=3", 3, "Tłumaczenie zapisano. Ten sam tekst wpisano też w 3 wierszach bez zatwierdzonego tłumaczenia z tym samym angielskim tekstem.")]
    [InlineData("saved=true&filled=1", 1, "Tłumaczenie zapisano. Ten sam tekst wpisano też w 1 wierszu bez zatwierdzonego tłumaczenia z tym samym angielskim tekstem.")]
    [InlineData("filled=2", 2, "Ten sam tekst wpisano w 2 wierszach bez zatwierdzonego tłumaczenia z tym samym angielskim tekstem. Ten wiersz już go miał, więc się nie zmienił.")]
    [InlineData("saved=true&filled=0", 0, "Tłumaczenie zapisano. Nie było już wierszy bez zatwierdzonego tłumaczenia z tym samym tekstem angielskim.")]
    [InlineData("filled=0", 0, "Nie było już wierszy bez zatwierdzonego tłumaczenia z tym samym tekstem angielskim. Ten wiersz już miał ten tekst, więc nic nie zapisano.")]
    [InlineData("saved=true&filled=0", 3, "Tłumaczenie zapisano. Pozostałe wiersze, które wypełnia „Zapisz we wszystkich identycznych”, już miały ten tekst.")]
    [InlineData("filled=0", 3, "Wszystkie wiersze, które wypełnia „Zapisz we wszystkich identycznych”, już miały ten tekst, więc nic nie zapisano.")]
    public async Task Get_AfterAFill_ShowsOneLineThatNamesTheFilledRows(string flags, int rowsToFill, string expected)
    {
        // Arrange: after a fill the other rows are drafts with this text, so the panel still counts them (#1648).
        StubTranslationSystem translationSystem = new() { RowsToFill = rowsToFill };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        string page = await ReadPageAsync(browser, $"{EditorAddress}&{flags}");

        // Assert
        FillLine().Match(page).Groups["line"].Value.ShouldBe(expected);
        FillLine().Count(page).ShouldBe(1);
    }

    [Theory]
    [InlineData("saved=true&filled=3", "Tłumaczenie zapisano. Ten sam tekst wpisano też w 3 wierszach bez zatwierdzonego tłumaczenia z tym samym angielskim tekstem.")]
    [InlineData("saved=true&filled=0", "Tłumaczenie zapisano. Pozostałe wiersze, które wypełnia „Zapisz we wszystkich identycznych”, już miały ten tekst.")]
    [InlineData("filled=0", "Wszystkie wiersze, które wypełnia „Zapisz we wszystkich identycznych”, już miały ten tekst, więc nic nie zapisano.")]
    public async Task Get_AfterAFillWhenTheRowFailsToLoad_StillShowsTheFillLine(string flags, string expected)
    {
        // Arrange: the fill happened even when the reload after its redirect fails (#1122).
        StubTranslationSystem translationSystem = new() { RowsToFill = 0, RowLoads = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        string page = await ReadPageAsync(browser, $"{EditorAddress}&{flags}");

        // Assert
        FillLine().Match(page).Groups["line"].Value.ShouldBe(expected);
        FillButton().IsMatch(page).ShouldBeFalse();
    }

    [Fact]
    public async Task Get_AfterAFillThatWroteNothingWhenThePanelFails_DoesNotSayThatNoRowWasLeft()
    {
        // Arrange: the page cannot tell, and drafts that already hold the text are the usual reason (#1648).
        StubTranslationSystem translationSystem = new() { RowsToFill = 3, PanelFails = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        string page = await ReadPageAsync(browser, $"{EditorAddress}&filled=0");

        // Assert
        FillLine().Match(page).Groups["line"].Value.ShouldBe(
            "Wszystkie wiersze, które wypełnia „Zapisz we wszystkich identycznych”, już miały ten tekst, więc nic nie zapisano.");
    }

    [Fact]
    public async Task Get_WithACountThatIsNotANumber_ShowsThePageWithoutTheFillLine()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsToFill = 0 };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        string page = await ReadPageAsync(browser, $"{EditorAddress}&saved=true&filled=-1");

        // Assert
        page.ShouldContain("Tłumaczenie zapisano.");
        page.ShouldNotContain("Ten sam tekst wpisano");
    }

    public EditorFillIdenticalTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<textarea id="translated"[^>]*>\n(?<text>[^<]*)</textarea>""")]
    private static partial Regex TranslatedTextarea();

    [GeneratedRegex("""<textarea id="translated-recovery"[^>]*>(?<text>[^<]*)</textarea>""")]
    private static partial Regex RecoveryTextarea();

    /// <summary>The green line after the redirect.</summary>
    [GeneratedRegex("""<div class="status-message status-success" role="status">\s*<p>(?<line>[^<]*)</p>""")]
    private static partial Regex FillLine();

    /// <summary>The fill button in any attribute order.</summary>
    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="fill")[^>]*>(?<label>[^<]*)</button>""")]
    private static partial Regex FillButton();

    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="fill-anyway")[^>]*>Zapisz we wszystkich mimo to</button>""")]
    private static partial Regex FillAnywayButton();

    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="save-anyway")[^>]*>Zapisz mimo to</button>""")]
    private static partial Regex SaveAnywayButton();

    private static async Task<string> ReadPageAsync(CookieJarBrowser browser, string address)
    {
        using HttpResponseMessage response = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, address));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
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

    /// <summary>A null <paramref name="saveAction"/> is a press of „Zapisz”, which sends no value.</summary>
    private static HttpRequestMessage FillPost(
        string antiforgeryToken,
        string typed,
        string? saveAction,
        string address = EditorAddress)
    {
        Dictionary<string, string> fields = new()
        {
            ["_handler"] = "save-translation",
            ["__RequestVerificationToken"] = antiforgeryToken,
            ["DraftField"] = typed
        };
        if (saveAction is not null)
        {
            fields["SaveAction"] = saveAction;
        }

        return new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(fields) };
    }

    private static HttpResponseMessage Problem(HttpStatusCode status, string errorCode)
    {
        ProblemDetails problem = new() { Status = (int)status, Title = "Refused" };
        problem.Extensions["errorCode"] = errorCode;
        return new HttpResponseMessage(status)
        {
            Content = JsonContent.Create(problem, mediaType: new MediaTypeHeaderValue("application/problem+json"))
        };
    }

    /// <summary>
    /// The service document, the row, its panel with the fill link while rows to fill exist, the fill and the
    /// save. The fill answers with the counts it is told to.
    /// </summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<FillIdenticalTranslationsRequest> _fills = new();
        private readonly ConcurrentQueue<SaveTranslatedTextRequest> _upserts = new();
        private int _panelReads;
        private int _fillAttempts;
        private int _upsertAttempts;

        /// <summary>The glossary terms of the row as it loads (spec 0024).</summary>
        public IReadOnlyList<GlossaryTermResponse> RowTerms { get; init; } = [];

        /// <summary>The panel's count: the empty rows and the drafts with the same English.</summary>
        public int RowsToFill { get; init; }

        /// <summary>The rows to fill that hold another text than this row. Left out, all of them do.</summary>
        public int? RowsWithOtherText { get; init; }

        public bool PanelFails { get; init; }

        public bool PanelFailsAfterTheFirstRead { get; init; }

        public string? StoredTranslatedText { get; init; } = StoredText;

        public bool RowLoads { get; init; } = true;

        public bool OffersPanel { get; init; } = true;

        /// <summary>False leaves the save link out, as on a row removed after the page was shown.</summary>
        public bool RowEditable { get; init; } = true;

        public HttpStatusCode UpsertAnswer { get; init; } = HttpStatusCode.OK;

        public HttpStatusCode FillAnswer { get; init; } = HttpStatusCode.OK;

        public string? FillErrorCode { get; init; }

        public Exception? FillException { get; init; }

        public int FilledCount { get; init; }

        public bool TranslationSaved { get; init; } = true;

        public IReadOnlyList<FillIdenticalTranslationsRequest> Fills => [.. _fills];

        public IReadOnlyList<SaveTranslatedTextRequest> Upserts => [.. _upserts];

        public int PanelReads => _panelReads;

        public int FillAttempts => _fillAttempts;

        public int UpsertAttempts => _upsertAttempts;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");

            if (uri.GetLeftPart(UriPartial.Path) == $"{TmsOrigin}/")
            {
                return StubAnswers.HateoasJson(new DiscoveryResponse("tms")
                {
                    Links =
                    [
                        new LinkDto(CollectionHref.AbsoluteUri, Rels.Translations, "GET"),

                        // The signed-in marker: without it the website takes the session for dead after this answer.
                        new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                    ]
                });
            }

            if (uri == RowHref && request.Method == HttpMethod.Get)
            {
                return RowLoads
                    ? StubAnswers.HateoasJson(Row(StoredTranslatedText) with { GlossaryTerms = RowTerms })
                    : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            if (uri == PanelHref && request.Method == HttpMethod.Get)
            {
                int read = Interlocked.Increment(ref _panelReads);
                return PanelFails || PanelFailsAfterTheFirstRead && read > 1
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : StubAnswers.HateoasJson(Panel());
            }

            if (uri == FillHref && request.Method == HttpMethod.Post)
            {
                Interlocked.Increment(ref _fillAttempts);
                if (FillException is not null)
                {
                    throw FillException;
                }

                FillIdenticalTranslationsRequest fill = await request.Content.ShouldNotBeNull()
                    .ReadFromJsonAsync<FillIdenticalTranslationsRequest>(cancellationToken)
                    ?? throw new InvalidOperationException("A fill with no body.");
                _fills.Enqueue(fill);
                return FillAnswer == HttpStatusCode.OK
                    ? StubAnswers.HateoasJson(new FillIdenticalTranslationsResponse(Row(fill.TranslatedText), FilledCount, TranslationSaved))
                    : Problem(FillAnswer, FillErrorCode ?? "Some.Code");
            }

            if (uri == UpsertHref && request.Method == HttpMethod.Put)
            {
                // A refused save's body is not read: the website sends a 5xx save three times, and a body is
                // read only once.
                Interlocked.Increment(ref _upsertAttempts);
                if (UpsertAnswer != HttpStatusCode.OK)
                {
                    return Problem(UpsertAnswer, "Some.Code");
                }

                SaveTranslatedTextRequest upsert = await request.Content.ShouldNotBeNull()
                    .ReadFromJsonAsync<SaveTranslatedTextRequest>(cancellationToken)
                    ?? throw new InvalidOperationException("An upsert with no body.");
                _upserts.Enqueue(upsert);
                return StubAnswers.HateoasJson(Row(upsert.TranslatedText));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private SameSourceTextTranslationsResponse Panel()
        {
            SameSourceTextItemResponse twin = new(
                TranslationId.Create(Guid.NewGuid()), FileId, GossipId + 1, null, TranslationStatus.Untranslated, null);

            return new SameSourceTextTranslationsResponse([twin], TotalCount: 1, HasConflictingTranslations: false, RowsToFill, RowsWithOtherText ?? RowsToFill)
            {
                Links = RowsToFill > 0 ? [new LinkDto(FillHref.AbsoluteUri, Rels.FillIdentical, "POST")] : []
            };
        }

        private TranslationDetailResponse Row(string? translatedText) =>
            new(
                TranslationId.Create(Guid.Parse(RowId)),
                FileId,
                GossipId,
                SourceText,
                ArgsOrder: null,
                ArgsId: null,
                translatedText,
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                translatedText is null ? TranslationStatus.Untranslated : TranslationStatus.Draft,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: DateTimeOffset.UnixEpoch)
            {
                Links = RowLinks()
            };

        private List<LinkDto> RowLinks()
        {
            List<LinkDto> links = [];
            if (RowEditable)
            {
                links.Add(new LinkDto(UpsertHref.AbsoluteUri, Rels.Upsert, "PUT"));
            }

            if (OffersPanel)
            {
                links.Add(new LinkDto(PanelHref.AbsoluteUri, Rels.SameSourceText, "GET"));
            }

            return links;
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

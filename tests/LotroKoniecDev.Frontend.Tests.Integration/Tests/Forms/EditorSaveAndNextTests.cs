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
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// "Zapisz i następny" (#1490, spec 0018) and "Następny" (#1585) on a posted form, which bUnit cannot bind:
/// which button was pressed, the text the form showed, the slip stop and „Zapisz mimo to” (#1571), the save, the
/// read of the rows after the place and the redirect. Also the approve form, with the answer to a refused
/// approve (#1524).
/// </summary>
public sealed partial class EditorSaveAndNextTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3302";
    private const string NextRowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3303";
    private const int FileId = 620756992;
    private const long GossipId = 1003;

    /// <summary>The English ends with no line break, so the save drops the line breaks at the end of the Polish.</summary>
    private const string SourceText = "Hello.";

    private const string StoredText = "Cześć.";
    private const string Place = "azo2MjA3NTY5OTI6MTAwMw";
    private const string NextPlace = "azo2MjA3NTY5OTI6MTAwNA";

    /// <summary>The list the editor came from, as "Edytuj" writes it, with the row's place last.</summary>
    private const string ListState = "page=2&search=axe&status=Untranslated&pageSize=25";

    private const string EditorAddress = $"/editor/{RowId}?{ListState}&place={Place}";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    /// <summary>A glossary term of the row's English, whose agreed Polish „Cześć.” and „Witaj.” do not have.</summary>
    private static readonly GlossaryTermResponse Shirriff = new(
        GlossaryEntryId.Create(), "Shirriff", "Szeryf", Note: null, OtherPolishForms: [], WarnsWhenMissing: true);

    private static readonly Uri UpsertHref = new($"{TmsOrigin}/advertised/upsert");
    private static readonly Uri ApproveHref = new($"{TmsOrigin}/advertised/translations/{RowId}/approve");
    private static readonly Guid WaitingProposalId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5b6");
    private static readonly Guid LiveProposalId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5b8");
    private static readonly DateTimeOffset RowUpdatedAt = new(2026, 11, 28, 12, 30, 15, 123, TimeSpan.Zero);
    private static readonly Uri RowHref = new($"{TmsOrigin}/advertised/translations/{RowId}");
    private static readonly Uri CollectionHref = new($"{TmsOrigin}/advertised/translations");

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_WithAStoredTextThatStartsWithALineBreak_WritesOneLineBreakForTheBrowserToDrop()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { StoredTranslatedText = "\nX" };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, EditorAddress));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe("\nX");
        ShownTextField().Match(page).Groups["text"].Value.ShouldBe("\nX");
        page.ShouldContain("Zapisz i następny");
    }

    [Fact]
    public async Task Post_SaveAndNext_WithAChangedText_SavesAndOpensTheNextRowOnThePageTheApiNames()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(3) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{NextRowId}?page=3&search=axe&status=Untranslated&pageSize=25&place={NextPlace}&previousSaved=true");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj.")]);
        translationSystem.ListReads.ShouldBe(
            [$"?search=axe&status=Untranslated&after={Place}&page=2&pageSize=25"]);
    }

    [Theory]
    [InlineData(StoredText, StoredText)]
    [InlineData(StoredText, StoredText + "\r\n\r\n")]
    [InlineData(StoredText, StoredText + "\u0007")]
    [InlineData("Pierwsza\r\nDruga.", "Pierwsza\r\nDruga.")]
    [InlineData("\r\nCześć.", "\r\nCześć.")]
    public async Task Post_SaveAndNext_WithTheShownTextUnchanged_SendsNoSaveAndOpensTheNextRowWithNoLine(
        string shown,
        string typed)
    {
        // Arrange: the save would drop the line breaks at the end and the U+0007, so they do not count as a change.
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed, shown, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{NextRowId}?page=2&search=axe&status=Untranslated&pageSize=25&place={NextPlace}");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SaveAndNext_WithAnUnchangedTextThatHasSlips_MovesOnWithoutASave()
    {
        // Arrange: the row already holds this text with its slips (a space at the end, no full stop), as after
        // „Zapisz mimo to”. Some slips are right in Polish, so a press with no change moves on before any slip
        // check (Q4, spec 0018).
        StubTranslationSystem translationSystem = new() { StoredTranslatedText = "Cześć ", RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(
            antiforgeryToken,
            typed: "Cześć ",
            shown: "Cześć ",
            saveAction: "next",
            address: $"{EditorAddress}&saved=true"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{NextRowId}?page=2&search=axe&status=Untranslated&pageSize=25&place={NextPlace}");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SaveAndNext_WhenSomeoneSavedANewerTextAfterThePageLoaded_LeavesTheNewerText()
    {
        // Arrange: the translator walks on without editing; the row now holds another person's text.
        StubTranslationSystem translationSystem = new() { StoredTranslatedText = "Nowszy tekst.", RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: StoredText, shown: StoredText, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Post_SaveAndNext_OnAnUntranslatedRowWithABlankField_StillSendsTheSaveAndShowsItsRefusal(string blank)
    {
        // Arrange: an empty field on an untranslated row stays a failed save (owner decision of 2026-11-24). A
        // blank shown text never counts as unchanged, so a field of spaces goes to the save and its refusal too.
        StubTranslationSystem translationSystem = new()
        {
            StoredTranslatedText = null,
            UpsertAnswer = HttpStatusCode.BadRequest,
            RowsAfter = NextRowOnPage(2)
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: blank, shown: blank, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest(blank)]);
        translationSystem.ListReads.ShouldBeEmpty();
        (await posted.Content.ReadAsStringAsync()).ShouldContain("status-message status-error");
    }

    [Fact]
    public async Task Post_SaveAndNext_WhenTheSaveFails_StaysWithTheTypedTextTheShownTextAndNoOldLine()
    {
        // Arrange: someone else saved the row after the page loaded, so the save is refused. The form posts to
        // its own address, so the last redirect's flags come along.
        StubTranslationSystem translationSystem = new()
        {
            StoredTranslatedText = "Nowszy tekst.",
            UpsertAnswer = HttpStatusCode.Conflict,
            RowsAfter = NextRowOnPage(2)
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(
            antiforgeryToken,
            typed: "Witaj.",
            shown: StoredText,
            saveAction: "next",
            address: $"{EditorAddress}&previousSaved=true&nextFailed=true"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe("Witaj.");
        ShownTextField().Match(page).Groups["text"].Value.ShouldBe(StoredText);
        page.ShouldNotContain("Poprzednie tłumaczenie zapisano.");
        page.ShouldNotContain("Nie udało się otworzyć następnego wiersza.");
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SaveAndNext_WithSlips_SendsNoSaveAndStaysWithMimoToNextToNext()
    {
        // Arrange: a space at the end and no full stop, which the English has (#1571, spec 0018).
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Cześć ", shown: StoredText, saveAction: "next"));

        // Assert: a stop sends nothing, which only the stand-in API can show.
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.ListReads.ShouldBeEmpty();
        page.ShouldContain("Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.");
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe("Cześć ");
        ShownTextField().Match(page).Groups["text"].Value.ShouldBe(StoredText);
        Match next = NextButton().Match(page);
        Match nextAnyway = NextAnywayButton().Match(page);
        next.Success.ShouldBeTrue();
        nextAnyway.Success.ShouldBeTrue();
        next.Index.ShouldBeLessThan(nextAnyway.Index);
        page.ShouldNotContain("Tłumaczenie zapisano.");
    }

    [Fact]
    public async Task Post_SaveAndNext_WithoutTheAgreedPolishOfATerm_SendsNoSaveAndStays()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2), RowTerms = [Shirriff], SavedRowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("W angielskim jest termin „Shirriff”, a w tłumaczeniu brakuje ustalonego „Szeryf”.");
        NextAnywayButton().IsMatch(page).ShouldBeTrue();
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SaveAndNext_WhenAReviewerAddedTheTermDuringTheSave_SavesAndStays()
    {
        // Arrange: the row loaded on the post has no term yet, and the save's answer has it.
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2), SavedRowTerms = [Shirriff] };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorAddress}&saved=true");
        translationSystem.Upserts.Count.ShouldBe(1);
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Save_WithSlipsOnARowWithAPlace_StopsWithTheMimoToThatStaysOnTheRow()
    {
        // Arrange: „Zapisz mimo to” repeats the pressed button, and „Zapisz” stays on the row (spec 0018).
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Cześć ", shown: StoredText, saveAction: null));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Upserts.ShouldBeEmpty();
        SaveAnywayButton().IsMatch(page).ShouldBeTrue();
        NextAnywayButton().IsMatch(page).ShouldBeFalse();
        NextButton().IsMatch(page).ShouldBeTrue();
    }

    [Fact]
    public async Task Post_NextAnyway_WithSlips_SavesTheTextAsTypedAndOpensTheNextRow()
    {
        // Arrange: „Zapisz mimo to” repeats "Zapisz i następny" (owner decision of 2026-11-25 on #1490).
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Cześć ", shown: StoredText, saveAction: "next-anyway"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{NextRowId}?page=2&search=axe&status=Untranslated&pageSize=25&place={NextPlace}&previousSaved=true");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Cześć ")]);
    }

    [Fact]
    public async Task Post_NextAnyway_WithTheShownTextUnchanged_SendsNoSaveAndOpensTheNextRow()
    {
        // Arrange: the translator undid the edit after the stop; the unchanged check still comes first.
        StubTranslationSystem translationSystem = new() { StoredTranslatedText = "Cześć ", RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Cześć ", shown: "Cześć ", saveAction: "next-anyway"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{NextRowId}?page=2&search=axe&status=Untranslated&pageSize=25&place={NextPlace}");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_NextAnyway_WithoutAPlace_SavesAndStaysAsSaveDoes()
    {
        // Arrange: a hand-made post, since the page draws no "next" button without a place.
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(
            antiforgeryToken, typed: "Cześć ", shown: StoredText, saveAction: "next-anyway", address: $"/editor/{RowId}?{ListState}"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?{ListState}&saved=true");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Cześć ")]);
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Witaj.", "saved")]
    [InlineData(StoredText, "unchanged")]
    public async Task Post_SaveAndNext_AfterTheLastRow_GoesBackToTheListOnThePageTheApiNames(string typed, string note)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsAfter = NoRowAfterThePlace(lastPage: 3) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed, shown: StoredText, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/translations?page=3&search=axe&status=Untranslated&pageSize=25&lastRow={note}");
    }

    [Theory]
    [InlineData("Witaj.", "&saved=true&nextFailed=true")]
    [InlineData(StoredText, "&nextFailed=true")]
    public async Task Post_SaveAndNext_WhenTheRowsAfterCannotBeRead_StaysOnTheRowWithTheLines(string typed, string flags)
    {
        // Arrange: no RowsAfter, so the list read fails.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed, shown: StoredText, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorAddress}{flags}");
    }

    [Fact]
    public async Task Post_Save_WithAPlace_StaysOnTheRowAndKeepsThePlace()
    {
        // Arrange: "Zapisz" sends no button value.
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: StoredText, shown: StoredText, saveAction: null));

        // Assert: an unchanged text is saved, as "Zapisz" does today.
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorAddress}&saved=true");
        translationSystem.Upserts.Count.ShouldBe(1);
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SaveAndNext_WithoutAPlace_SavesAndStaysAsSaveDoes()
    {
        // Arrange: a hand-made post, since the page draws no button without a place.
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(
            antiforgeryToken, typed: StoredText, shown: StoredText, saveAction: "next", address: $"/editor/{RowId}?{ListState}"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?{ListState}&saved=true");
        translationSystem.Upserts.Count.ShouldBe(1);
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(StoredText, true)]
    [InlineData(StoredText + "\r\n", false)]
    public async Task Post_SaveAndNext_WhenTheRowDoesNotLoad_ComparesTheTextsExactlyAndSavesNothing(string typed, bool movesOn)
    {
        // Arrange: without the row the English is unknown, so so is its rule for line breaks at the end. A
        // changed text has no save address without the row, so it stays on the page (#1588).
        StubTranslationSystem translationSystem = new() { RowLoads = false, RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed, shown: StoredText, saveAction: "next"));

        // Assert
        posted.StatusCode.ShouldBe(movesOn ? HttpStatusCode.Redirect : HttpStatusCode.OK);
        (posted.Headers.Location?.OriginalString ?? string.Empty).Contains($"/editor/{NextRowId}?", StringComparison.Ordinal)
            .ShouldBe(movesOn);
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SaveAndNext_TwiceOneAfterTheOther_OpensTheSameNextRowBothTimes()
    {
        // Arrange: a double click that the browser sends as two posts of the same form.
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage first = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "next"));
        using HttpResponseMessage second = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "next"));

        // Assert: the shown text did not change, so the second post saves too and the warnings rule still holds.
        first.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"&place={NextPlace}&previousSaved=true");
        second.Headers.Location.ShouldNotBeNull().OriginalString.ShouldBe(first.Headers.Location.OriginalString);
        translationSystem.Upserts.Count.ShouldBe(2);
        translationSystem.ListReads.Distinct().Count().ShouldBe(1);
    }

    [Fact]
    public async Task Post_Approve_WithAPlace_StaysOnTheRowAndKeepsThePlace()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { Approvable = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ApprovePost(EditorAddress, antiforgeryToken, ShownApproveFields()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorAddress}&approved=true");
    }

    [Fact]
    public async Task Post_Approve_SendsTheProposalAndTheTimeTheFormShowedToTheProposalsApproveHref()
    {
        // Arrange: the API refuses an approve when the row changed after the page showed it (spec 0014).
        StubTranslationSystem translationSystem = new() { Approvable = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}?saved=true", antiforgeryToken, ShownApproveFields()));

        // Assert: only the approve href answers, and the flag of an earlier save does not stay.
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?approved=true");
        translationSystem.Approves.ShouldHaveSingleItem().ShouldBe(new ApproveTranslationRequest(WaitingProposalId, RowUpdatedAt));
    }

    [Fact]
    public async Task Post_Approve_SendsWhatThePageShowedEvenWhenTheFreshRowHoldsOtherValues()
    {
        // Arrange: the row changed between the render and the post. Only the posted values tell the API what
        // the reviewer saw, so a fresh row's values must never replace them (spec 0014).
        StubTranslationSystem translationSystem = new() { Approvable = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        Guid shownProposal = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5ff");
        DateTimeOffset shownAt = RowUpdatedAt.AddMinutes(-5);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ApprovePost(
            $"/editor/{RowId}",
            antiforgeryToken,
            new Dictionary<string, string>
            {
                ["ProposalIdField"] = shownProposal.ToString(),
                ["UpdatedAtField"] = shownAt.ToString("O", CultureInfo.InvariantCulture)
            }));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Approves.ShouldHaveSingleItem().ShouldBe(new ApproveTranslationRequest(shownProposal, shownAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_ApproveAgain_SendsTheLiveProposalAndTheTimeTheFormShowed(bool aProposalWaitsToo)
    {
        // Arrange: after a game update the row is "Do ponownego sprawdzenia" and its last approved text can be
        // approved again; the post names the live proposal (spec 0014). The approved-already shortcut must not
        // take it, because the row is not approved.
        StubTranslationSystem translationSystem = new() { NeedsReviewWithALiveText = true, AlsoWaiting = aProposalWaitsToo };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ApprovePost(
            $"/editor/{RowId}",
            antiforgeryToken,
            new Dictionary<string, string>
            {
                ["ProposalIdField"] = LiveProposalId.ToString(),
                ["UpdatedAtField"] = RowUpdatedAt.ToString("O", CultureInfo.InvariantCulture)
            }));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?approved=true");
        translationSystem.Approves.ShouldHaveSingleItem().ShouldBe(new ApproveTranslationRequest(LiveProposalId, RowUpdatedAt));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_Approve_WhenTheTextInTheFieldHasAnotherMarkerCount_AsksToFixItAndShowsTheCounts(
        bool aProposalWaitsToo)
    {
        // Arrange: an import added a marker. The field shows the waiting text, else the live one (#1524).
        StubTranslationSystem translationSystem = new()
        {
            NeedsReviewWithALiveText = true,
            AlsoWaiting = aProposalWaitsToo,
            EnglishUnderReview = "Hello, <--DO_NOT_TOUCH!-->.",
            ApproveRefusedWith = "TranslationEntity.TranslatedText.PlaceholderCountMismatch"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ApprovePost(
            $"/editor/{RowId}",
            antiforgeryToken,
            ApproveFieldsFor(aProposalWaitsToo ? WaitingProposalId : LiveProposalId)));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Popraw liczbę znaczników i zapisz ponownie.");
        page.ShouldContain("w tekście angielskim 1,");
        page.ShouldNotContain("Nie można ponownie zatwierdzić starego tekstu");
        translationSystem.Approves.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_Approve_WhenNothingIsLiveAndTheTextHasAnotherMarkerCount_AsksToFixIt()
    {
        // Arrange: the row has only the waiting text, so there is no old text to talk about (#1524).
        StubTranslationSystem translationSystem = new()
        {
            Approvable = true,
            ApproveRefusedWith = "TranslationEntity.TranslatedText.PlaceholderCountMismatch"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}", antiforgeryToken, ShownApproveFields()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Popraw liczbę znaczników i zapisz ponownie.");
        page.ShouldNotContain("Nie można ponownie zatwierdzić starego tekstu");
    }

    [Theory]
    [InlineData("Witaj, <--DO_NOT_TOUCH!-->.", false)]
    [InlineData("Witaj.", true)]
    public async Task Post_ApproveAgain_WhenTheOldTextHasAnotherMarkerCountAndANewerOneWaits_PointsToTheNewerText(
        string waitingText,
        bool showsTheCounts)
    {
        // Arrange: the field shows the newer text, so "fix it and save" would point at the wrong one (#1524).
        StubTranslationSystem translationSystem = new()
        {
            NeedsReviewWithALiveText = true,
            AlsoWaiting = true,
            EnglishUnderReview = "Hello, <--DO_NOT_TOUCH!-->.",
            WaitingText = waitingText,
            ApproveRefusedWith = "TranslationEntity.TranslatedText.PlaceholderCountMismatch"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}", antiforgeryToken, ApproveFieldsFor(LiveProposalId)));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(
            "Nie można ponownie zatwierdzić starego tekstu, bo ma inną liczbę znaczników <--DO_NOT_TOUCH!--> niż obecny tekst angielski.");
        page.ShouldContain("Sprawdź nowszy tekst, który czeka na zatwierdzenie.");
        page.ShouldNotContain("Popraw liczbę znaczników i zapisz ponownie.");
        page.Contains("Liczba znaczników się nie zgadza", StringComparison.Ordinal).ShouldBe(showsTheCounts);
    }

    [Fact]
    public async Task Post_ApproveAgain_WhenTheApproveIsRefusedForAnotherReason_ShowsThatReason()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            NeedsReviewWithALiveText = true,
            AlsoWaiting = true,
            ApproveRefusedWith = "TranslationEntity.StaleProposal"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}", antiforgeryToken, ApproveFieldsFor(LiveProposalId)));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie zatwierdzono.");
        page.ShouldNotContain("Nie można ponownie zatwierdzić starego tekstu");
    }

    [Fact]
    public async Task Post_SaveAndNext_WhenTheEnglishChangedDuringTheSave_JudgesTheWaitingTextAndStays()
    {
        // Arrange: the typed text passes the check against the English loaded on the post, but an import changed
        // the English before the save answered. On the approved row the API answers with the text in the game,
        // which fits the new English, and the saved text, which waits (spec 0014) and lacks its full stop now.
        StubTranslationSystem translationSystem = new()
        {
            RowsAfter = NextRowOnPage(2),
            SaveKeepsTheLiveText = "Cześć",
            SaveAnswersWithSourceText = "Hello"
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "next"));

        // Assert: the waiting text's slip keeps the translator on the row with the saved line (#1490).
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorAddress}&saved=true");
        translationSystem.Upserts.Count.ShouldBe(1);
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Approve_WhenThePostedProposalIsAlreadyLive_RedirectsAsApprovedWithoutAnotherApprove()
    {
        // Arrange: a double click on "Zatwierdź"; the first post made the proposal live.
        StubTranslationSystem translationSystem = new() { AlreadyApproved = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}", antiforgeryToken, ShownApproveFields()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?approved=true");
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Approve_ADoubleClickOnApproveAgain_RedirectsAsApprovedWithoutAnotherApprove()
    {
        // Arrange: the first click approved the last approved text again, which made a new copy of the posted
        // proposal live, so the fresh row offers no approve (spec 0014, "Retries").
        StubTranslationSystem translationSystem = new() { AlreadyApproved = true, LiveIsAnApprovedAgainCopy = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}", antiforgeryToken, ShownApproveFields()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?approved=true");
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Post_Approve_WhenTheLiveTextIsAnotherProposal_SendsNoApproveAndSaysThereIsNothingToApprove(
        bool aCopyOfAnotherProposal)
    {
        // Arrange: someone replaced the waiting text the page showed and another admin approved the new one,
        // as itself or as a copy of another proposal. Nothing the caller saw was approved.
        StubTranslationSystem translationSystem = new()
        {
            AlreadyApproved = true,
            LiveIsAnotherProposal = true,
            LiveCopiesAnotherProposal = aCopyOfAnotherProposal
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}", antiforgeryToken, ShownApproveFields()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Ten wiersz nie ma już nic do zatwierdzenia.");
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Approve_WhenTheFreshRowOffersNoApproveAnyMore_SendsNoApproveAndSaysThereIsNothingToApprove()
    {
        // Arrange: someone approved or replaced the text after the render, so the fresh row has no approve link.
        StubTranslationSystem translationSystem = new() { Approvable = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            ApprovePost($"/editor/{RowId}", antiforgeryToken, ShownApproveFields()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync())
            .ShouldContain("Ten wiersz nie ma już nic do zatwierdzenia.");
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Save_WhenTheRowBecameReadOnlyAfterThePageWasShown_ShowsTheRefusalAndKeepsTheTypedText()
    {
        // Arrange: the game update removed the row meanwhile, so the fresh row has no save link and the page
        // refuses the save itself, with the API's sentence for it (spec 0001, #1588). The typed text has slips
        // against "Hello.", so this also proves that a row with no save link gets no slip stop (#1571).
        StubTranslationSystem translationSystem = new() { RowEditable = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/editor/{RowId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "save-translation",
                ["__RequestVerificationToken"] = antiforgeryToken,
                ["DraftField"] = "Mój niezapisany tekst"
            })
        });

        // Assert: never the bad request page.
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tego tłumaczenia nie można edytować — odpowiadający mu tekst został usunięty z gry.");
        page.ShouldContain("Ten wiersz jest tylko do odczytu.", Case.Sensitive);
        page.ShouldContain("Mój niezapisany tekst");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Save_WhenAnImportLeftTheRowNothingToTranslate_SaysSoAndKeepsTheTypedText()
    {
        // Arrange: the game changed the English after the page was shown (#1421). The text is still in the game,
        // so the refusal for a removed row would be false. The typed text differs from "Hello." in its placeholder
        // count and its last character, and no warning may ask to correct a text the row cannot take.
        StubTranslationSystem translationSystem = new()
        {
            RowEditable = false,
            StoredTranslatedText = null,
            RowStatus = TranslationStatus.NothingToTranslate
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/editor/{RowId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "save-translation",
                ["__RequestVerificationToken"] = antiforgeryToken,
                ["DraftField"] = "Mój niezapisany tekst <--DO_NOT_TOUCH!-->"
            })
        });

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tego wiersza nie można tłumaczyć — w tekście angielskim nie ma nic do przetłumaczenia.");
        page.ShouldContain("W tekście angielskim nie ma nic do przetłumaczenia, więc ten wiersz jest tylko do odczytu.");
        page.ShouldNotContain("usunięty z gry");
        page.ShouldContain("Mój niezapisany tekst");
        page.ShouldNotContain("status-warning");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "2026-11-28T12:30:15.1230000+00:00")]
    [InlineData("not-a-guid", "2026-11-28T12:30:15.1230000+00:00")]
    [InlineData("0193c4a1-2b3c-7d4e-8f50-61728394a5b6", null)]
    [InlineData("0193c4a1-2b3c-7d4e-8f50-61728394a5b6", "not a time")]
    public async Task Post_Approve_WithoutTheProposalOrTheTimeTheFormShowed_SendsNoApproveAndSaysTheTextChanged(
        string? proposalId,
        string? updatedAt)
    {
        // Arrange: without both values the website cannot say what the reviewer saw, so it approves nothing.
        StubTranslationSystem translationSystem = new() { Approvable = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        Dictionary<string, string> fields = [];
        if (proposalId is not null)
        {
            fields["ProposalIdField"] = proposalId;
        }

        if (updatedAt is not null)
        {
            fields["UpdatedAtField"] = updatedAt;
        }

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ApprovePost($"/editor/{RowId}", antiforgeryToken, fields));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync())
            .ShouldContain("Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie zatwierdzono.");
        translationSystem.Approves.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "", "")]
    [InlineData(null, "Witaj.", "")]
    [InlineData(StoredText, "Witaj.", StoredText)]
    [InlineData(StoredText, "", StoredText)]
    [InlineData(StoredText, "Cześć ", StoredText)]
    public async Task Post_Next_WithAnyText_SendsNoSaveAndOpensTheNextRowWithNoLine(
        string? stored,
        string typed,
        string shown)
    {
        // Arrange: the typed text is dropped, a blank or a slip included (owner decisions of 2026-11-27 on #1585).
        StubTranslationSystem translationSystem = new() { StoredTranslatedText = stored, RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed, shown, saveAction: "skip"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{NextRowId}?page=2&search=axe&status=Untranslated&pageSize=25&place={NextPlace}");
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.ListReads.ShouldBe(
            [$"?search=axe&status=Untranslated&after={Place}&page=2&pageSize=25"]);
    }

    [Fact]
    public async Task Post_Next_AfterTheLastRow_GoesBackToTheListWithOnlyTheLastRowNote()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { RowsAfter = NoRowAfterThePlace(lastPage: 3) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "skip"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            "/translations?page=3&search=axe&status=Untranslated&pageSize=25&lastRow=unchanged");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Next_WhenTheRowsAfterCannotBeRead_StaysOnTheRowWithOnlyTheNextFailedLine()
    {
        // Arrange: no RowsAfter, so the list read fails. The form posts to its own address, so the flags of the
        // last redirect come along and must not come back.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(
            antiforgeryToken,
            typed: "Witaj.",
            shown: StoredText,
            saveAction: "skip",
            address: $"{EditorAddress}&saved=true&previousSaved=true"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorAddress}&nextFailed=true");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Next_WithoutAPlace_SendsNoSaveAndShowsTheRowAgain()
    {
        // Arrange: a hand-made post, since the page draws no button without a place.
        StubTranslationSystem translationSystem = new() { RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(
            antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "skip", address: $"/editor/{RowId}?{ListState}"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?{ListState}");
        translationSystem.Upserts.ShouldBeEmpty();
        translationSystem.ListReads.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_Next_WhenTheRowDoesNotLoad_SendsNoSaveAndOpensTheNextRow()
    {
        // Arrange: the recovery form carries the same form name, so the post still reaches the button's branch.
        StubTranslationSystem translationSystem = new() { RowLoads = false, RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction: "skip"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith(
            $"/editor/{NextRowId}?page=2&search=axe&status=Untranslated&pageSize=25&place={NextPlace}");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("next")]
    public async Task Post_Save_WhenTheSaveFails_StillShowsNext(string? saveAction)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.Conflict, RowsAfter = NextRowOnPage(2) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, typed: "Witaj.", shown: StoredText, saveAction));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        NextButton().IsMatch(page).ShouldBeTrue();
    }

    public EditorSaveAndNextTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The page writes one line break before the text, which the browser drops (spec 0018).</summary>
    [GeneratedRegex("""<textarea id="translated"[^>]*>\n(?<text>[^<]*)</textarea>""")]
    private static partial Regex TranslatedTextarea();

    [GeneratedRegex("""<input type="hidden" name="ShownTextField" value="(?<text>[^"]*)""")]
    private static partial Regex ShownTextField();

    /// <summary>"Następny" in any attribute order.</summary>
    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="skip")[^>]*>Następny</button>""")]
    private static partial Regex NextButton();

    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="next-anyway")[^>]*>Zapisz mimo to</button>""")]
    private static partial Regex NextAnywayButton();

    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="save-anyway")[^>]*>Zapisz mimo to</button>""")]
    private static partial Regex SaveAnywayButton();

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

    private static HttpRequestMessage SavePost(
        string antiforgeryToken,
        string typed,
        string shown,
        string? saveAction,
        string address = EditorAddress)
    {
        Dictionary<string, string> fields = new()
        {
            ["_handler"] = "save-translation",
            ["__RequestVerificationToken"] = antiforgeryToken,
            ["DraftField"] = typed,
            ["ShownTextField"] = shown
        };
        if (saveAction is not null)
        {
            fields["SaveAction"] = saveAction;
        }

        return new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(fields) };
    }

    private static PaginationResponse<TranslationListItemResponse> NextRowOnPage(int page) =>
        new()
        {
            Items =
            [
                new TranslationListItemResponse(
                    TranslationId.Create(Guid.Parse(NextRowId)),
                    FileId,
                    GossipId + 1,
                    "Next.",
                    null,
                    TranslationStatus.Untranslated,
                    null,
                    DateTimeOffset.UnixEpoch)
                {
                    Place = NextPlace
                }
            ],
            Page = page,
            PageSize = 25,
            TotalCount = 60
        };

    private static PaginationResponse<TranslationListItemResponse> NoRowAfterThePlace(int lastPage) =>
        new()
        {
            Items = [],
            Page = lastPage,
            PageSize = 25,
            TotalCount = 60
        };

    private static Dictionary<string, string> ShownApproveFields() => ApproveFieldsFor(WaitingProposalId);

    private static Dictionary<string, string> ApproveFieldsFor(Guid proposalId) =>
        new()
        {
            ["ProposalIdField"] = proposalId.ToString(),
            ["UpdatedAtField"] = RowUpdatedAt.ToString("O", CultureInfo.InvariantCulture)
        };

    private static HttpRequestMessage ApprovePost(string address, string antiforgeryToken, Dictionary<string, string> fields)
    {
        Dictionary<string, string> form = new(fields)
        {
            ["_handler"] = "approve-translation",
            ["__RequestVerificationToken"] = antiforgeryToken
        };

        return new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(form) };
    }

    /// <summary>
    /// The service document, the row, its save and approve, and the list read with <c>after</c>. A save
    /// answers with the saved text, as the API does.
    /// </summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<SaveTranslatedTextRequest> _upserts = new();
        private readonly ConcurrentQueue<ApproveTranslationRequest> _approves = new();
        private readonly ConcurrentQueue<string> _listReads = new();

        public string? StoredTranslatedText { get; init; } = StoredText;

        public bool RowLoads { get; init; } = true;

        public bool Approvable { get; init; }

        /// <summary>False leaves the save link out, as on a removed row.</summary>
        public bool RowEditable { get; init; } = true;

        /// <summary>The status of the plain row; null follows the stored text.</summary>
        public TranslationStatus? RowStatus { get; init; }

        /// <summary>The row's text is live and nothing waits, as after an approve of the waiting proposal.</summary>
        public bool AlreadyApproved { get; init; }

        /// <summary>With <see cref="AlreadyApproved"/>, the live proposal is a new copy, as after an approval again.</summary>
        public bool LiveIsAnApprovedAgainCopy { get; init; }

        /// <summary>With <see cref="AlreadyApproved"/>, the live proposal is another proposal than the posted one.</summary>
        public bool LiveIsAnotherProposal { get; init; }

        /// <summary>With <see cref="LiveIsAnotherProposal"/>, that proposal is an approved-again copy of yet another one.</summary>
        public bool LiveCopiesAnotherProposal { get; init; }

        /// <summary>"Do ponownego sprawdzenia" with a last approved text the admin may approve again.</summary>
        public bool NeedsReviewWithALiveText { get; init; }

        /// <summary>With <see cref="NeedsReviewWithALiveText"/>, a newer proposal waits too.</summary>
        public bool AlsoWaiting { get; init; }

        /// <summary>With <see cref="NeedsReviewWithALiveText"/>, the row's current English.</summary>
        public string EnglishUnderReview { get; init; } = SourceText;

        /// <summary>With <see cref="AlsoWaiting"/>, the text of the newer proposal.</summary>
        public string WaitingText { get; init; } = "Witaj.";

        /// <summary>The error code of a refused approve; null approves.</summary>
        public string? ApproveRefusedWith { get; init; }

        /// <summary>The save answers as the API does on an approved row: this text stays live, the saved one waits.</summary>
        public string? SaveKeepsTheLiveText { get; init; }

        /// <summary>With <see cref="SaveKeepsTheLiveText"/>, the save answers with this English, as after an import.</summary>
        public string? SaveAnswersWithSourceText { get; init; }

        /// <summary>The glossary terms of the row as it loads (spec 0024).</summary>
        public IReadOnlyList<GlossaryTermResponse> RowTerms { get; init; } = [];

        /// <summary>The glossary terms in the save's answer.</summary>
        public IReadOnlyList<GlossaryTermResponse> SavedRowTerms { get; init; } = [];

        public HttpStatusCode UpsertAnswer { get; init; } = HttpStatusCode.OK;

        /// <summary>Null makes the list read fail.</summary>
        public PaginationResponse<TranslationListItemResponse>? RowsAfter { get; init; }

        public IReadOnlyList<SaveTranslatedTextRequest> Upserts => [.. _upserts];

        public IReadOnlyList<ApproveTranslationRequest> Approves => [.. _approves];

        public IReadOnlyList<string> ListReads => [.. _listReads];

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

            if (uri.GetLeftPart(UriPartial.Path) == CollectionHref.AbsoluteUri && request.Method == HttpMethod.Get)
            {
                _listReads.Enqueue(uri.Query);
                return RowsAfter is null
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : StubAnswers.HateoasJson(RowsAfter);
            }

            if (uri == UpsertHref && request.Method == HttpMethod.Put)
            {
                SaveTranslatedTextRequest upsert = await request.Content.ShouldNotBeNull()
                    .ReadFromJsonAsync<SaveTranslatedTextRequest>(cancellationToken)
                    ?? throw new InvalidOperationException("An upsert with no body.");
                _upserts.Enqueue(upsert);
                if (UpsertAnswer == HttpStatusCode.OK)
                {
                    return StubAnswers.HateoasJson(SaveKeepsTheLiveText is { } live
                        ? ApprovedRowWithAWaitingSave(SaveAnswersWithSourceText ?? SourceText, live, upsert.TranslatedText)
                        : Row(upsert.TranslatedText) with { GlossaryTerms = SavedRowTerms });
                }

                return new HttpResponseMessage(UpsertAnswer);
            }

            if (uri == ApproveHref && request.Method == HttpMethod.Post)
            {
                ApproveTranslationRequest approve = await request.Content.ShouldNotBeNull()
                    .ReadFromJsonAsync<ApproveTranslationRequest>(cancellationToken)
                    ?? throw new InvalidOperationException("An approve with no body.");
                _approves.Enqueue(approve);
                return ApproveRefusedWith is { } errorCode
                    ? Refusal(errorCode)
                    : new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        /// <summary>The website picks its text by the code alone, so one status serves every refusal.</summary>
        private static HttpResponseMessage Refusal(string errorCode)
        {
            ProblemDetails problem = new() { Status = (int)HttpStatusCode.BadRequest, Title = "Refused" };
            problem.Extensions["errorCode"] = errorCode;
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(problem, mediaType: new MediaTypeHeaderValue("application/problem+json"))
            };
        }

        private static TranslationProposalResponse Proposal(
            Guid id,
            string text,
            TranslationProposalOutcome outcome,
            bool approvable) =>
            new(
                TranslationProposalId.Create(id),
                text,
                new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
                TranslationProposalOrigin.Save,
                CopiedFromProposalId: null,
                outcome,
                RowUpdatedAt,
                DecidedBy: null,
                DecidedAt: null)
            {
                Links = approvable ? [new LinkDto(ApproveHref.AbsoluteUri, Rels.Approve, "POST")] : []
            };

        private static TranslationDetailResponse ApprovedRowWithAWaitingSave(string sourceText, string live, string saved) =>
            new(
                TranslationId.Create(Guid.Parse(RowId)),
                FileId,
                GossipId,
                sourceText,
                ArgsOrder: null,
                ArgsId: null,
                live,
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                TranslationStatus.Approved,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: RowUpdatedAt)
            {
                Links = [new LinkDto(UpsertHref.AbsoluteUri, Rels.Upsert, "PUT")],
                LiveProposal = Proposal(LiveProposalId, live, TranslationProposalOutcome.Approved, approvable: false),
                WaitingProposal = Proposal(WaitingProposalId, saved, TranslationProposalOutcome.Waiting, approvable: false)
            };

        private TranslationDetailResponse Row(string? translatedText)
        {
            if (NeedsReviewWithALiveText)
            {
                return new TranslationDetailResponse(
                    TranslationId.Create(Guid.Parse(RowId)),
                    FileId,
                    GossipId,
                    EnglishUnderReview,
                    ArgsOrder: null,
                    ArgsId: null,
                    StoredText,
                    PreviousSourceText: "Hi.",
                    Submitter: null,
                    Approver: null,
                    TranslationStatus.NeedsReview,
                    CreatedAt: DateTimeOffset.UnixEpoch,
                    UpdatedAt: RowUpdatedAt)
                {
                    Links = [new LinkDto(UpsertHref.AbsoluteUri, Rels.Upsert, "PUT")],
                    LiveProposal = Proposal(LiveProposalId, StoredText, TranslationProposalOutcome.Approved, approvable: true),
                    WaitingProposal = AlsoWaiting
                        ? Proposal(WaitingProposalId, WaitingText, TranslationProposalOutcome.Waiting, approvable: true)
                        : null
                };
            }

            List<LinkDto> links = RowEditable ? [new LinkDto(UpsertHref.AbsoluteUri, Rels.Upsert, "PUT")] : [];
            TranslationProposalResponse? waiting = translatedText is null
                ? null
                : new TranslationProposalResponse(
                    TranslationProposalId.Create(WaitingProposalId),
                    translatedText,
                    new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
                    TranslationProposalOrigin.Save,
                    CopiedFromProposalId: null,
                    TranslationProposalOutcome.Waiting,
                    RowUpdatedAt,
                    DecidedBy: null,
                    DecidedAt: null)
                {
                    Links = Approvable ? [new LinkDto(ApproveHref.AbsoluteUri, Rels.Approve, "POST")] : []
                };

            return new TranslationDetailResponse(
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
                RowStatus
                    ?? (AlreadyApproved ? TranslationStatus.Approved
                        : translatedText is null ? TranslationStatus.Untranslated : TranslationStatus.Draft),
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: RowUpdatedAt)
            {
                Links = links,
                WaitingProposal = AlreadyApproved ? null : waiting,
                LiveProposal = AlreadyApproved && waiting is not null
                    ? waiting with
                    {
                        Id = LiveIsAnApprovedAgainCopy || LiveIsAnotherProposal ? TranslationProposalId.Create() : waiting.Id,
                        Origin = LiveIsAnApprovedAgainCopy || LiveCopiesAnotherProposal
                            ? TranslationProposalOrigin.ApprovedAgain
                            : waiting.Origin,
                        CopiedFromProposalId = LiveIsAnApprovedAgainCopy ? waiting.Id
                            : LiveCopiesAnotherProposal ? TranslationProposalId.Create()
                            : null,
                        Outcome = TranslationProposalOutcome.Approved,
                        Links = []
                    }
                    : null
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

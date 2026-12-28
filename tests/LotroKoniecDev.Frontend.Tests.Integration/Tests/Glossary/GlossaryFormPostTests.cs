using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Glossary;

/// <summary>
/// The glossary page's forms as a browser posts them (spec 0024). bUnit binds no posted form, so what the
/// website sends to the API and where it redirects shows only here.
/// </summary>
public sealed class GlossaryFormPostTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string EntryId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const int CurrentVersion = 42;
    private const int SeenVersion = 41;
    private const int TermsInTheLoadFile = 342;

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private static readonly Uri ListHref = new($"{TmsOrigin}/advertised/glossary");
    private static readonly Uri EntryHref = new($"{ListHref.AbsoluteUri}/{EntryId}");
    private static readonly Uri ImportHref = new($"{ListHref.AbsoluteUri}/import");

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Post_AddForm_SendsTheTypedTermAndOpensTheListAtIt()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act: a browser sends a textarea's line breaks as CRLF.
        using HttpResponseMessage posted = await browser.SendAsync(TermPost(
            "/glossary?page=2", "add-term", antiforgeryToken, "Stout-axe", "Krzepki Topór",
            note: "lud", otherForms: "Krzepcy\r\n\r\n Krzepkich Toporów \r\n"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith("/glossary?search=Stout-axe&done=added");
        CreateGlossaryEntryRequest sent = translationSystem.Created.ShouldHaveSingleItem();
        (sent.EnglishTerm, sent.PolishTerm, sent.Note, sent.WarnsWhenMissing).ShouldBe(("Stout-axe", "Krzepki Topór", "lud", true));
        sent.OtherPolishForms.ShouldBe(["Krzepcy", "Krzepkich Toporów"]);
    }

    [Fact]
    public async Task Post_AddForm_WithTheWarningUnticked_SendsItOff()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost("/glossary", "add-term", antiforgeryToken, "Friend", "Znajomy", warns: false));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Created.ShouldHaveSingleItem().WarnsWhenMissing.ShouldBeFalse();
    }

    [Fact]
    public async Task Post_AddForm_WhenTheApiRefusesTheTerm_KeepsTheTypedTextNextToThePolishReason()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { WriteAnswer = Refusal(HttpStatusCode.UnprocessableEntity, "GlossaryEntry.AlreadyExists") };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost("/glossary?done=added", "add-term", antiforgeryToken, "Shirriff", "Szeryf", note: "moja notatka", warns: false));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Glosariusz ma już ten termin z tym samym polskim odpowiednikiem.");
        page.ShouldContain("value=\"moja notatka\"");
        page.ShouldContain("<details class=\"panel glossary-add\" open");
        page.ShouldNotContain("Dodano termin.");
        page.ShouldNotContain("value=\"true\" checked");
    }

    [Fact]
    public async Task Post_AddForm_WhenTheTermAppearedAfterThePageReadTheList_ShowsTheTermNextToTheRefusal()
    {
        // Arrange: the first click of a double click adds the term after the second one read an empty glossary.
        StubTranslationSystem translationSystem = new() { ListHasTheEntry = false };
        translationSystem.WriteAnswer = () =>
        {
            translationSystem.ListHasTheEntry = true;
            return Refusal(HttpStatusCode.Conflict, "GlossaryEntry.AlreadyExists")();
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost("/glossary", "add-term", antiforgeryToken, "Shirriff", "Szeryf"));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Glosariusz ma już ten termin z tym samym polskim odpowiednikiem.");
        page.ShouldContain($"id=\"term-{EntryId}\"");
        page.ShouldNotContain("Brak terminów");
    }

    [Fact]
    public async Task Post_AddForm_WhenTheListDoesNotLoadAgainAfterTheRefusal_KeepsThePageAndTheTypedText()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        translationSystem.WriteAnswer = () =>
        {
            translationSystem.ListLoads = false;
            return Refusal(HttpStatusCode.UnprocessableEntity, "GlossaryEntry.AlreadyExists")();
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost("/glossary", "add-term", antiforgeryToken, "Shirriff", "Szeryf", note: "moja notatka"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Glosariusz ma już ten termin z tym samym polskim odpowiednikiem.");
        page.ShouldContain($"id=\"term-{EntryId}\"");
        page.ShouldContain("value=\"moja notatka\"");
    }

    [Fact]
    public async Task Post_AddForm_WhenTheApiRefusesTheTerm_KeepsTheListOnTheSamePageOfTheSearch()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { WriteAnswer = Refusal(HttpStatusCode.UnprocessableEntity, "GlossaryEntry.AlreadyExists") };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost("/glossary?search=Shirriff&page=2", "add-term", antiforgeryToken, "Shirriff", "Szeryf"));

        // Assert: every read of the list, the one after the refusal too, asks for what the address names.
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        translationSystem.ListQueries.Distinct().ShouldHaveSingleItem().ShouldBe("?search=Shirriff&page=2&pageSize=100");
    }

    [Fact]
    public async Task Post_ChangeForm_SendsTheVersionTheFormSawAndGoesBackToTheSamePage()
    {
        // Arrange: the fresh list holds another version than the form was opened with.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(TermPost(
            $"/glossary?search=a&page=2&edit={EntryId}", "change-term", antiforgeryToken, "Shirriff", "Szeryf Shire",
            seenVersion: SeenVersion));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString
            .ShouldEndWith($"/glossary?search=a&page=2&done=changed#term-{EntryId}");
        UpdateGlossaryEntryRequest sent = translationSystem.Updated.ShouldHaveSingleItem();
        sent.PolishTerm.ShouldBe("Szeryf Shire");
        sent.Version.ShouldBe(SeenVersion);
    }

    [Fact]
    public async Task Post_ChangeForm_WhenSomeoneChangedTheTermMeanwhile_KeepsTheTypedTextAndTheOldVersion()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { WriteAnswer = Refusal(HttpStatusCode.Conflict, "GlossaryEntry.ChangedMeanwhile") };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(TermPost(
            $"/glossary?search=a&edit={EntryId}", "change-term", antiforgeryToken, "Shirriff", "Moja wersja", seenVersion: SeenVersion));

        // Assert: with the fresh version in the form, a second press would overwrite the other person's change.
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Ktoś zmienił ten termin po otwarciu formularza.");
        page.ShouldContain($"href=\"/glossary?search=a&edit={EntryId}\">Otwórz termin jeszcze raz</a>");
        page.ShouldContain("value=\"Moja wersja\"");
        page.ShouldContain($"name=\"TermInput.Version\" value=\"{SeenVersion}\"");
        page.ShouldNotContain($"name=\"TermInput.Version\" value=\"{CurrentVersion}\"");
    }

    [Theory]
    [InlineData("change-term", "edit")]
    [InlineData("remove-term", "confirm-delete")]
    public async Task Post_AFormOfATermThatIsGone_SaysSoAndSendsNothing(string formName, string parameter)
    {
        // Arrange: somebody removed the term after the page was shown (#1122).
        StubTranslationSystem translationSystem = new() { ListHasTheEntry = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(TermPost(
            $"/glossary?{parameter}={EntryId}", formName, antiforgeryToken, "Shirriff", "Szeryf", seenVersion: SeenVersion));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tego terminu nie ma już na tej stronie glosariusza.");
        page.ShouldContain($"href=\"/glossary/history?entry={EntryId}\">Historia terminu</a>");
        page.ShouldNotContain("Nie możesz już zmieniać glosariusza.");
        translationSystem.Writes.ShouldBe(0);
    }

    [Theory]
    [InlineData("change-term", $"/glossary?search=Szeryf&edit={EntryId}")]
    [InlineData("remove-term", $"/glossary?confirm-delete={EntryId}")]
    public async Task Post_TheSecondClickOfADoubleClick_DoesNotSayThatNothingChanged(string formName, string address)
    {
        // Arrange: the first click removes the term, or gives it a text that the search in the address misses.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        using HttpResponseMessage first = await browser.SendAsync(
            TermPost(address, formName, antiforgeryToken, "Shirriff", "Pogranicznik", seenVersion: CurrentVersion));
        first.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.ListHasTheEntry = false;

        // Act
        using HttpResponseMessage second = await browser.SendAsync(
            TermPost(address, formName, antiforgeryToken, "Shirriff", "Pogranicznik", seenVersion: CurrentVersion));

        // Assert
        string page = WebUtility.HtmlDecode(await second.Content.ReadAsStringAsync());
        page.ShouldNotContain("Niczego nie zmieniono.");
        page.ShouldContain("Tego terminu nie ma już na tej stronie glosariusza.");
        translationSystem.Writes.ShouldBe(1);
    }

    [Theory]
    [InlineData("change-term", "/glossary")]
    [InlineData("change-term", "/glossary?edit=zzz")]
    [InlineData("remove-term", "/glossary?confirm-delete=00000000-0000-0000-0000-000000000000")]
    public async Task Post_AFormWhoseAddressNamesNoTerm_StillDrawsTheList(string formName, string address)
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost(address, formName, antiforgeryToken, "Shirriff", "Szeryf", seenVersion: SeenVersion));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tego terminu nie ma już na tej stronie glosariusza.");
        page.ShouldContain("data-testid=\"glossary-entry\"");
        page.ShouldNotContain("Historia terminu");
        translationSystem.Writes.ShouldBe(0);
    }

    [Fact]
    public async Task Post_RemoveForm_SendsTheDeleteAndConfirmsIt()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            $"/glossary?page=2&confirm-delete={EntryId}", "remove-term", antiforgeryToken, []));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith("/glossary?page=2&done=removed");
        translationSystem.Removals.ShouldBe(1);
    }

    [Fact]
    public async Task Post_ImportForm_WithTheLoadFileOfTheRepo_SendsEveryTermOnceAndShowsTheCounts()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        byte[] loadFile = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "wiki-terms.json"));

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ImportPost(antiforgeryToken, loadFile));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString
            .ShouldEndWith($"/glossary?added={TermsInTheLoadFile}&alreadyPresent=0");
        translationSystem.Imported.ShouldHaveSingleItem().Entries.Count.ShouldBe(TermsInTheLoadFile);
    }

    [Fact]
    public async Task Post_ImportForm_WithABrokenFile_SendsNothingAndSaysWhy()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ImportPost(antiforgeryToken, "[{ broken"u8.ToArray()));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync())
            .ShouldContain("Nie udało się odczytać pliku. Wybierz plik JSON z listą terminów.");
        translationSystem.Writes.ShouldBe(0);
    }

    [Fact]
    public async Task Post_ImportForm_WhenOneTermIsRefused_ShowsWhichOne()
    {
        // Arrange: only the API's own message carries the place in the file (ADR-0044 §4).
        StubTranslationSystem translationSystem = new()
        {
            WriteAnswer = Refusal(HttpStatusCode.BadRequest, "Glossary.InvalidImportEntry", "Entry 2 ('Bounder'): no letter.")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ImportPost(
            antiforgeryToken, Encoding.UTF8.GetBytes("""[{ "englishTerm": "Bounder", "polishTerm": "-" }]""")));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Plik ma termin, którego nie można dodać. Nie dodano żadnego terminu.");
        page.ShouldContain("Entry 2 ('Bounder')");
    }

    [Fact]
    public async Task Post_AddForm_WithNoneOfItsFields_SendsEmptyTextsAndShowsTheRefusal()
    {
        // Arrange: the API words the refusal, so the website sends what it got.
        StubTranslationSystem translationSystem = new()
        {
            WriteAnswer = Refusal(HttpStatusCode.BadRequest, "GlossaryEntry.EnglishTerm.NullOrEmpty")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost("/glossary", "add-term", antiforgeryToken, []));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync()).ShouldContain("Podaj termin angielski.");
        CreateGlossaryEntryRequest sent = translationSystem.Created.ShouldHaveSingleItem();
        (sent.EnglishTerm, sent.PolishTerm).ShouldBe((string.Empty, string.Empty));
        sent.OtherPolishForms.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("zzz")]
    [InlineData("99999999999")]
    public async Task Post_ChangeForm_WithNoReadableVersionAndNoTexts_SendsEmptyValuesAndShowsTheRefusal(string? postedVersion)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { WriteAnswer = Refusal(HttpStatusCode.BadRequest, "Glossary.Validation") };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        Dictionary<string, string> fields = postedVersion is null ? [] : new() { ["TermInput.Version"] = postedVersion };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost($"/glossary?edit={EntryId}", "change-term", antiforgeryToken, fields));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync()).ShouldContain("Podane dane glosariusza są nieprawidłowe.");
        UpdateGlossaryEntryRequest sent = translationSystem.Updated.ShouldHaveSingleItem();
        (sent.EnglishTerm, sent.PolishTerm, sent.Version).ShouldBe((string.Empty, string.Empty, 0));
    }

    [Fact]
    public async Task Post_ChangeForm_WhenTheApiRefusesTheText_ShowsTheReasonWithNoLinkToReopenTheTerm()
    {
        // Arrange: nobody changed the term meanwhile, so opening it again would only lose the typed text.
        StubTranslationSystem translationSystem = new() { WriteAnswer = Refusal(HttpStatusCode.UnprocessableEntity, "GlossaryEntry.AlreadyExists") };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(TermPost(
            $"/glossary?edit={EntryId}", "change-term", antiforgeryToken, "Shirriff", "Stróż", seenVersion: SeenVersion));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Glosariusz ma już ten termin z tym samym polskim odpowiednikiem.");
        page.ShouldNotContain("Otwórz termin jeszcze raz");
    }

    [Fact]
    public async Task Post_ChangeForm_WhenTheApiRefusesTheText_KeepsItOnlyInTheChangeForm()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { WriteAnswer = Refusal(HttpStatusCode.UnprocessableEntity, "GlossaryEntry.AlreadyExists") };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(TermPost(
            $"/glossary?edit={EntryId}", "change-term", antiforgeryToken, "Shirriff", "Moja wersja", seenVersion: SeenVersion));

        // Assert: the page draws the add form too.
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("id=\"new-polish\"");
        page.Split("value=\"Moja wersja\"").Length.ShouldBe(2);
    }

    [Fact]
    public async Task Post_RemoveForm_WhenTheApiRefusesIt_ShowsTheReasonAndDoesNotConfirm()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { WriteAnswer = Refusal(HttpStatusCode.NotFound, "GlossaryEntry.NotFound") };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            $"/glossary?confirm-delete={EntryId}", "remove-term", antiforgeryToken, []));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync()).ShouldContain("Tego terminu nie ma już w glosariuszu.");
    }

    [Theory]
    [InlineData("add-term", "/glossary")]
    [InlineData("import-terms", "/glossary")]
    [InlineData("change-term", $"/glossary?edit={EntryId}")]
    [InlineData("remove-term", $"/glossary?confirm-delete={EntryId}")]
    public async Task Post_ByACallerWhoMayNoLongerChangeTheGlossary_ShowsTheListAndSendsNothing(string formName, string address)
    {
        // Arrange: the role went away after the page was shown, so the fresh list draws none of these forms (#1122).
        StubTranslationSystem translationSystem = new() { CallerMayWrite = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost(address, formName, antiforgeryToken, "Shirriff", "Stróż", seenVersion: SeenVersion));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await posted.Content.ReadAsStringAsync()).ShouldContain("data-testid=\"glossary-entry\"");
        translationSystem.Writes.ShouldBe(0);
    }

    [Theory]
    [InlineData("add-term", "/glossary?done=added")]
    [InlineData("change-term", $"/glossary?edit={EntryId}&done=changed")]
    [InlineData("remove-term", $"/glossary?confirm-delete={EntryId}&done=removed")]
    public async Task Post_WhenTheListCannotBeLoaded_ShowsOnlyTheLoadError(string formName, string address)
    {
        // Arrange: nothing was sent, so neither the line of an older redirect nor „Niczego nie zmieniono” is true.
        StubTranslationSystem translationSystem = new() { ListLoads = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost(address, formName, antiforgeryToken, "Shirriff", "Stróż", seenVersion: SeenVersion));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Usługa jest chwilowo niedostępna.");
        page.ShouldNotContain("class=\"status-message");
        translationSystem.Writes.ShouldBe(0);
    }

    [Theory]
    [InlineData("add-term", "/glossary", false, true, true)]
    [InlineData("change-term", $"/glossary?edit={EntryId}", false, true, true)]
    [InlineData("add-term", "/glossary", true, false, true)]
    [InlineData("change-term", $"/glossary?edit={EntryId}", true, true, false)]
    public async Task Post_AFormThePageCannotHandle_KeepsTheTypedTextToCopy(
        string formName,
        string address,
        bool listLoads,
        bool callerMayWrite,
        bool listHasTheEntry)
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            ListLoads = listLoads,
            CallerMayWrite = callerMayWrite,
            ListHasTheEntry = listHasTheEntry
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(TermPost(
            address, formName, antiforgeryToken, "Lore-master", "Moja wersja", note: "moja notatka", otherForms: "Moje formy",
            seenVersion: SeenVersion));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Strona nie wysłała teraz tego tekstu.");
        page.ShouldContain("value=\"Lore-master\"");
        page.ShouldContain("value=\"Moja wersja\"");
        page.ShouldContain("value=\"moja notatka\"");
        page.ShouldContain(">Moje formy</textarea>");
        translationSystem.Writes.ShouldBe(0);
    }

    [Theory]
    [InlineData("remove-term", $"/glossary?confirm-delete={EntryId}", true)]
    [InlineData("import-terms", "/glossary", true)]
    [InlineData("add-term", "/glossary", false)]
    public async Task Post_AFormWithNoTextToLose_ShowsNoTextToCopy(string formName, string address, bool cannotBeHandled)
    {
        // Arrange: an add that the API refuses keeps its text in its own form.
        StubTranslationSystem translationSystem = new()
        {
            ListLoads = !cannotBeHandled,
            WriteAnswer = Refusal(HttpStatusCode.UnprocessableEntity, "GlossaryEntry.AlreadyExists")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost(address, formName, antiforgeryToken, "Shirriff", "Szeryf", seenVersion: SeenVersion));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync()).ShouldNotContain("Strona nie wysłała teraz tego tekstu.");
    }

    [Fact]
    public async Task Post_NamingAFormThePageNeverHas_StillGetsTheBadRequest()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost("/glossary", "add-termx", antiforgeryToken, []));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("add-term", "/glossary", "Nie możesz już zmieniać glosariusza.")]
    [InlineData("import-terms", "/glossary", "Nie możesz już wczytywać terminów z pliku.")]
    [InlineData("change-term", $"/glossary?edit={EntryId}", "Nie możesz już zmieniać glosariusza.")]
    [InlineData("remove-term", $"/glossary?confirm-delete={EntryId}", "Nie możesz już zmieniać glosariusza.")]
    public async Task Post_ByACallerWhoMayNoLongerChangeTheGlossary_SaysWhyAndNotThatTheTermIsGone(
        string formName,
        string address,
        string reason)
    {
        // Arrange: the role went away after the page was shown, and the term is still in the fresh list.
        StubTranslationSystem translationSystem = new() { CallerMayWrite = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            TermPost(address, formName, antiforgeryToken, "Shirriff", "Stróż", seenVersion: SeenVersion));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Niczego nie zmieniono.");
        page.ShouldContain(reason);
        page.ShouldNotContain("Tego terminu nie ma już na tej stronie glosariusza.");
    }

    public GlossaryFormPostTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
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

    private static HttpRequestMessage TermPost(
        string address,
        string formName,
        string antiforgeryToken,
        string englishTerm,
        string polishTerm,
        string note = "",
        string otherForms = "",
        bool warns = true,
        int? seenVersion = null)
    {
        Dictionary<string, string> fields = new()
        {
            ["TermInput.EnglishTerm"] = englishTerm,
            ["TermInput.PolishTerm"] = polishTerm,
            ["TermInput.Note"] = note,
            ["TermInput.OtherPolishForms"] = otherForms
        };
        if (warns)
        {
            fields["TermInput.WarnsWhenMissing"] = "true";
        }

        if (seenVersion is { } version)
        {
            fields["TermInput.Version"] = version.ToString(CultureInfo.InvariantCulture);
        }

        return FormPost(address, formName, antiforgeryToken, fields);
    }

    private static HttpRequestMessage FormPost(
        string address, string formName, string antiforgeryToken, Dictionary<string, string> fields) =>
        new(HttpMethod.Post, address)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>(fields)
            {
                ["_handler"] = formName,
                ["__RequestVerificationToken"] = antiforgeryToken
            })
        };

    /// <summary>The upload form as a browser sends it: multipart, with the file.</summary>
    private static HttpRequestMessage ImportPost(string antiforgeryToken, byte[] content)
    {
        ByteArrayContent file = new(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        return new HttpRequestMessage(HttpMethod.Post, "/glossary")
        {
            Content = new MultipartFormDataContent
            {
                { new StringContent("import-terms"), "_handler" },
                { new StringContent(antiforgeryToken), "__RequestVerificationToken" },
                { file, "ImportInput.File", "wiki-terms.json" }
            }
        };
    }

    private static Func<HttpResponseMessage> Refusal(HttpStatusCode status, string errorCode, string detail = "English.") =>
        () => new HttpResponseMessage(status)
        {
            Content = JsonContent.Create(
                new { status = (int)status, title = "Refused", detail, errorCode },
                mediaType: new MediaTypeHeaderValue("application/problem+json"))
        };

    /// <summary>The service document, the list as the admin gets it, and the writes.</summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<CreateGlossaryEntryRequest> _created = new();
        private readonly ConcurrentQueue<UpdateGlossaryEntryRequest> _updated = new();
        private readonly ConcurrentQueue<ImportGlossaryEntriesRequest> _imported = new();
        private readonly ConcurrentQueue<string> _listQueries = new();
        private int _removals;

        public bool ListHasTheEntry { get; set; } = true;

        public bool ListLoads { get; set; } = true;

        /// <summary>False gives the list as a plain translator gets it, with no link to a write.</summary>
        public bool CallerMayWrite { get; init; } = true;

        /// <summary>The refusal of a write; null when every write goes through.</summary>
        public Func<HttpResponseMessage>? WriteAnswer { get; set; }

        public IReadOnlyList<CreateGlossaryEntryRequest> Created => [.. _created];

        public IReadOnlyList<UpdateGlossaryEntryRequest> Updated => [.. _updated];

        public IReadOnlyList<ImportGlossaryEntriesRequest> Imported => [.. _imported];

        public IReadOnlyList<string> ListQueries => [.. _listQueries];

        public int Removals => _removals;

        public int Writes => _created.Count + _updated.Count + _imported.Count + _removals;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");
            string address = uri.GetLeftPart(UriPartial.Path);

            if (address == $"{TmsOrigin}/")
            {
                return StubAnswers.HateoasJson(new DiscoveryResponse("tms")
                {
                    Links =
                    [
                        new LinkDto(ListHref.AbsoluteUri, Rels.Glossary, "GET"),

                        // The signed-in marker: without it the website takes the session for dead after this answer.
                        new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                    ]
                });
            }

            if (address == ListHref.AbsoluteUri && request.Method == HttpMethod.Get)
            {
                _listQueries.Enqueue(uri.Query);
                return ListLoads ? StubAnswers.HateoasJson(List()) : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            if (address == ListHref.AbsoluteUri && request.Method == HttpMethod.Post)
            {
                _created.Enqueue(await ReadAsync<CreateGlossaryEntryRequest>(request, cancellationToken));
                return WriteAnswer?.Invoke() ?? StubAnswers.HateoasJson(Entry(_created.Last().EnglishTerm));
            }

            if (address == EntryHref.AbsoluteUri && request.Method == HttpMethod.Put)
            {
                _updated.Enqueue(await ReadAsync<UpdateGlossaryEntryRequest>(request, cancellationToken));
                return WriteAnswer?.Invoke() ?? StubAnswers.HateoasJson(Entry("Shirriff"));
            }

            if (address == EntryHref.AbsoluteUri && request.Method == HttpMethod.Delete)
            {
                Interlocked.Increment(ref _removals);
                return WriteAnswer?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (address == ImportHref.AbsoluteUri && request.Method == HttpMethod.Post)
            {
                _imported.Enqueue(await ReadAsync<ImportGlossaryEntriesRequest>(request, cancellationToken));
                return WriteAnswer?.Invoke()
                       ?? StubAnswers.HateoasJson(new ImportGlossaryEntriesResponse(_imported.Last().Entries.Count, 0));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private PaginationResponse<GlossaryEntryResponse> List() =>
            new()
            {
                Items = ListHasTheEntry ? [CallerMayWrite ? Entry("Shirriff") : Entry("Shirriff") with { Links = [] }] : [],
                Page = 1,
                PageSize = 100,
                TotalCount = ListHasTheEntry ? 1 : 0,
                Links = CallerMayWrite
                    ? [new LinkDto(ListHref.AbsoluteUri, Rels.Create, "POST"), new LinkDto(ImportHref.AbsoluteUri, Rels.Import, "POST")]
                    : []
            };

        private static GlossaryEntryResponse Entry(string englishTerm) =>
            new(
                GlossaryEntryId.Create(Guid.Parse(EntryId)),
                englishTerm,
                "Szeryf",
                Note: null,
                OtherPolishForms: [],
                WarnsWhenMissing: true,
                CurrentVersion)
            {
                Links = [new LinkDto(EntryHref.AbsoluteUri, Rels.Update, "PUT"), new LinkDto(EntryHref.AbsoluteUri, Rels.Delete, "DELETE")]
            };

        private static async Task<T> ReadAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await request.Content.ShouldNotBeNull().ReadFromJsonAsync<T>(cancellationToken)
            ?? throw new InvalidOperationException("A write with no body.");
    }

    /// <summary>The auth API's service document, with no account links; nothing on this page needs more.</summary>
    private sealed class StubAuthSystem : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");

            return Task.FromResult(uri.GetLeftPart(UriPartial.Path) == $"{AuthOrigin}/"
                ? StubAnswers.HateoasJson(new AuthDiscoveryResponse("auth"))
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}

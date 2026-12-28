using System.Net;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using SentText = LotroKoniecDev.Frontend.Tests.Integration.Shared.OneRowTranslationSystem.SentText;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// The editor when someone else saved the row after the page was shown (#1589). The form posts the tag of the
/// text it showed, the stand-in API refuses a save of another text, and the page then shows that text, keeps the
/// typed one and carries the new tag. bUnit cannot show it: it never binds the posted form.
/// </summary>
public sealed partial class EditorStaleSaveTests : IClassFixture<ProductionFrontendFactory>
{
    private const string FirstText = "Pierwszy tekst.";
    private const string OtherText = "Cudzy tekst.";
    private const string TypedText = "Mój tekst.";
    private const string EditorAddress = $"/editor/{OneRowTranslationSystem.RowId}";
    private const string AddressWithAPlace = $"{EditorAddress}?search=axe&place=azo2MjA3NTY5OTI6MTAwMw";

    private const string StaleMessage =
        "Ktoś zapisał ten wiersz po tym, jak go otwarto. Poniżej jest tekst, który jest w nim teraz. "
        + "Twój tekst został w polu: jeśli nadal chcesz go zapisać, kliknij „Zapisz” jeszcze raz.";

    private const string NoTagMessage =
        "Nie wiadomo, czy ktoś zapisał ten wiersz po tym, jak go otwarto. Poniżej jest tekst, który jest w nim teraz. "
        + "Twój tekst został w polu: jeśli nadal chcesz go zapisać, kliknij „Zapisz” jeszcze raz.";

    private const string NotReadMessage =
        "Ktoś zapisał ten wiersz po tym, jak go otwarto, ale nie udało się wczytać jego tekstu. "
        + "Twój tekst został w polu. Kliknij „Zapisz”, aby spróbować jeszcze raz.";

    private readonly ProductionFrontendFactory _factory;

    [Theory]
    [InlineData(null)]
    [InlineData(FirstText)]
    public async Task Get_TheEditor_CarriesTheTagOfTheShownTextInItsFormAndInTheNameOfItsFirstField(string? shownText)
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = shownText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(EditorAddress);

        // Assert: Chromium matches a form by its first two named fields when it restores a typed text.
        string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        string tag = OneRowTranslationSystem.TagOf(shownText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(tag);
        FirstFieldName().Match(page).Groups["name"].Value.ShouldBe($"seen-text-{tag.Trim('"')}");
        page.ShouldNotContain("Teraz w wierszu:");
    }

    [Fact]
    public async Task Post_Save_WhenSomeoneSavedAfterThePageWasShown_ShowsTheirTextKeepsTheTypedOneAndCarriesTheNewTag()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));

        // Assert: the save names the text the page showed, although the fresh row already has another one.
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Saves.ShouldBe([new SentText(TypedText, OneRowTranslationSystem.TagOf(FirstText))]);
        translationSystem.RowReads.ShouldBe(1);
        page.ShouldContain(StaleMessage);
        CurrentRowText().Match(page).Groups["text"].Value.ShouldBe(OtherText);
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(TypedText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
        page.ShouldNotContain("Tłumaczenie zapisano.");
    }

    [Fact]
    public async Task Post_Save_ASecondTimeWithTheTagOfTheRefusal_SavesTheTypedText()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        using HttpResponseMessage refused = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));
        string tagOnThePage = TextTagField()
            .Match(WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync())).Groups["tag"].Value;

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(Post(antiforgeryToken, TypedText, tagOnThePage));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorAddress}?saved=true");
        translationSystem.ShownText.ShouldBe(TypedText);
    }

    [Fact]
    public async Task Post_Save_OnAnApprovedRowWithAWaitingText_ShowsTheTextThatWaits()
    {
        // Arrange: the live text did not change, so only the waiting one is news to the translator.
        OneRowTranslationSystem translationSystem = new() { LiveText = FirstText, ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        CurrentRowText().Match(page).Groups["text"].Value.ShouldBe(OtherText);
    }

    [Fact]
    public async Task Post_Save_WhenSomeoneSavesWhileThePostRuns_ReadsTheRowAgainAndShowsTheirText()
    {
        // Arrange: the row read at the start of the post still shows the page's text.
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = FirstText, SavedByAnotherPersonBeforeTheWrite = OtherText
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(StaleMessage);
        CurrentRowText().Match(page).Groups["text"].Value.ShouldBe(OtherText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Fact]
    public async Task Post_Save_WhenTheNewTextCannotBeRead_SaysSoAndKeepsTheTagThePagePosted()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = FirstText, SavedByAnotherPersonBeforeTheWrite = OtherText, RowLoadsAfterAWrite = false
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));

        // Assert: the next press is refused again, so nobody replaces a text the page never showed.
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(NotReadMessage);
        page.ShouldNotContain("Teraz w wierszu:");
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(TypedText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(FirstText));
    }

    [Fact]
    public async Task Post_Save_WhenTheRowTakesNoSaveAnyMoreByTheSecondRead_SaysSoAndKeepsTheTypedTextToCopy()
    {
        // Arrange: someone saves and an import removes the row while the post runs.
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = FirstText, SavedByAnotherPersonBeforeTheWrite = OtherText, RowOffersItsSaveAfterAWrite = false
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));

        // Assert: no message that names a „Zapisz” button the page no longer has.
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("odpowiadający mu tekst został usunięty z gry.");
        page.ShouldNotContain("kliknij „Zapisz”");
        page.ShouldContain("Tekst, którego nie zapisano");
        page.ShouldContain(TypedText);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("\"ą\"")]
    public async Task Post_Save_WithNoTagOfTheApi_ShowsTheCurrentTextAndCarriesItsTag(string? postedTag)
    {
        // Arrange: a page drawn before the form had the field posts none.
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(Post(antiforgeryToken, TypedText, postedTag));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Saves.ShouldBe([new SentText(TypedText, null)]);
        page.ShouldContain(NoTagMessage);
        CurrentRowText().Match(page).Groups["text"].Value.ShouldBe(OtherText);
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(TypedText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "Translations.Validation")]
    [InlineData(HttpStatusCode.Conflict, "Db.ConcurrencyConflict")]
    [InlineData(HttpStatusCode.TooManyRequests, "Translations.SaveBudgetExhausted")]
    public async Task Post_Save_RefusedForAnotherReason_KeepsTheTagThePagePosted(HttpStatusCode status, string code)
    {
        // Arrange: the fresh row shows a text the translator was never told about.
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText, Refusal = (status, code) };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(FirstText));
        page.ShouldNotContain("Teraz w wierszu:");
    }

    [Fact]
    public async Task Post_Save_ThatStopsOnASlip_KeepsTheTagThePagePosted()
    {
        // Arrange: no full stop, so nothing is sent (#1571).
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Mój tekst", FirstText));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Saves.ShouldBeEmpty();
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(FirstText));
    }

    [Fact]
    public async Task Post_Save_WithNoTagThatStopsOnASlip_DoesNotCarryTheFreshRowsTag()
    {
        // Arrange: a page drawn before the form had the field. The stop shows nobody the text that is in the row now.
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(Post(antiforgeryToken, "Mój tekst", tag: null));

        // Assert: with that tag, „Zapisz mimo to” would replace a text the page never showed.
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Zapisz mimo to");
        page.ShouldNotContain(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Fact]
    public async Task Post_SaveAnyway_RefusedForANewText_ShowsNoMimoToAndTheNextPressStopsOnTheSlipWithTheNewTag()
    {
        // Arrange: a refused save shows no „mimo to”, so the next press checks the slips again (#1571).
        const string typedWithASlip = "Mój tekst";
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage refused = await browser.SendAsync(
            SavePost(antiforgeryToken, typedWithASlip, FirstText, saveAction: "save-anyway"));
        string refusal = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        using HttpResponseMessage stopped = await browser.SendAsync(SavePost(antiforgeryToken, typedWithASlip, OtherText));
        string stop = WebUtility.HtmlDecode(await stopped.Content.ReadAsStringAsync());
        using HttpResponseMessage saved = await browser.SendAsync(
            SavePost(antiforgeryToken, typedWithASlip, OtherText, saveAction: "save-anyway"));

        // Assert
        refusal.ShouldContain(StaleMessage);
        refusal.ShouldContain("Inny znak na końcu niż w angielskim");
        refusal.ShouldNotContain("Zapisz mimo to");
        stop.ShouldContain("Zapisz mimo to");
        TextTagField().Match(stop).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.ShownText.ShouldBe(typedWithASlip);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(0, false)]
    public async Task Post_Fill_WhenSomeoneSavedAfterThePageWasShown_ShowsTheirTextAndCarriesItsTag(int emptyRows, bool sendsAFill)
    {
        // Arrange: with no empty row left the button saves this row alone, through the plain save (spec 0019).
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText, EmptyRows = emptyRows };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, FirstText, saveAction: "fill"));

        // Assert
        SentText sent = new(TypedText, OneRowTranslationSystem.TagOf(FirstText));
        translationSystem.Fills.ShouldBe(sendsAFill ? [sent] : []);
        translationSystem.Saves.ShouldBe(sendsAFill ? [] : [sent]);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(StaleMessage);
        CurrentRowText().Match(page).Groups["text"].Value.ShouldBe(OtherText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Fact]
    public async Task Post_SaveAndNext_WhenSomeoneSavedAfterThePageWasShown_StaysAndKeepsTheTextThePageShowedFirst()
    {
        // Arrange: as after any failed save, the next press still compares with the first text (#1490).
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, FirstText, saveAction: "next", address: AddressWithAPlace));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(StaleMessage);
        ShownTextField().Match(page).Groups["text"].Value.ShouldBe(FirstText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Theory]
    [InlineData(TypedText, "next", TypedText)]
    [InlineData(FirstText, "next", OtherText)]
    [InlineData(FirstText, null, FirstText)]
    public async Task Post_AfterARefusal_SavesEveryTextExceptTheFirstOneUnderZapiszINastepny(
        string typed, string? saveAction, string expectedInTheRow)
    {
        // Arrange: the page after the refusal shows the other text's tag and still the first shown text.
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        HttpRequestMessage post = Post(
            antiforgeryToken,
            typed,
            OneRowTranslationSystem.TagOf(OtherText),
            shownFirst: FirstText,
            saveAction: saveAction,
            address: AddressWithAPlace);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(post);

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.ShownText.ShouldBe(expectedInTheRow);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldContain(
            saveAction is null ? OneRowTranslationSystem.RowId : OneRowTranslationSystem.NextRowId);
    }

    [Fact]
    public async Task Post_Save_WhenTheRowDoesNotLoad_KeepsTheTagInTheRecoveryForm()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText, RowLoads = false };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, FirstText));

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("""<textarea id="translated-recovery""");
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(FirstText));
    }

    [Fact]
    public async Task Post_Approve_ThatStaysOnThePage_DrawsTheSaveFormWithTheTagOfTheTextItShows()
    {
        // Arrange: this row offers no approve, so the post stays, and the save form shows the fresh text.
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        HttpRequestMessage approve = new(HttpMethod.Post, EditorAddress)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "approve-translation",
                ["__RequestVerificationToken"] = antiforgeryToken
            })
        };

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(approve);

        // Assert
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(OtherText);
        TextTagField().Match(page).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    public EditorStaleSaveTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<textarea id="translated"[^>]*>\n(?<text>[^<]*)</textarea>""")]
    private static partial Regex TranslatedTextarea();

    [GeneratedRegex("""<input type="hidden" name="TextTagField" value="(?<tag>"[^"]*"|)""")]
    private static partial Regex TextTagField();

    [GeneratedRegex("""<input type="hidden" name="ShownTextField" value="(?<text>[^"]*)""")]
    private static partial Regex ShownTextField();

    /// <summary>The save form's first field after the one Blazor writes itself.</summary>
    [GeneratedRegex("""name="_handler" value="save-translation"[^>]*>\s*<input type="hidden" name="(?<name>[^"]*)""")]
    private static partial Regex FirstFieldName();

    [GeneratedRegex("""<p>Teraz w wierszu:</p>\s*<div class="editor-source">(?<text>[^<]*)</div>""")]
    private static partial Regex CurrentRowText();

    /// <summary>From a page that showed <paramref name="shown"/>.</summary>
    private static HttpRequestMessage SavePost(
        string antiforgeryToken,
        string typed,
        string shown,
        string? saveAction = null,
        string address = EditorAddress) =>
        Post(antiforgeryToken, typed, OneRowTranslationSystem.TagOf(shown), shown, saveAction, address);

    private static HttpRequestMessage Post(
        string antiforgeryToken,
        string typed,
        string? tag,
        string? shownFirst = null,
        string? saveAction = null,
        string address = EditorAddress)
    {
        Dictionary<string, string> fields = new()
        {
            ["_handler"] = "save-translation",
            ["__RequestVerificationToken"] = antiforgeryToken,
            ["DraftField"] = typed
        };
        AddWhenSet(fields, "TextTagField", tag);
        AddWhenSet(fields, "ShownTextField", shownFirst);
        AddWhenSet(fields, "SaveAction", saveAction);

        return new HttpRequestMessage(HttpMethod.Post, address) { Content = new FormUrlEncodedContent(fields) };
    }

    private static void AddWhenSet(Dictionary<string, string> fields, string name, string? value)
    {
        if (value is not null)
        {
            fields[name] = value;
        }
    }
}

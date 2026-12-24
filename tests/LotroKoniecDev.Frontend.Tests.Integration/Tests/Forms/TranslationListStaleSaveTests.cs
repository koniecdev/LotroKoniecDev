using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using SentText = LotroKoniecDev.Frontend.Tests.Integration.Shared.OneRowTranslationSystem.SentText;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// "Edytuj tutaj" on the list when someone else saved the row after the list was shown (#1589). The refusal shows
/// the row's current text in the open row, or in the recovery form when the save took the row out of the list's
/// filter. The page is streamed, so each test reads the last frame.
/// </summary>
public sealed partial class TranslationListStaleSaveTests : IClassFixture<ProductionFrontendFactory>
{
    private const string FirstText = "Pierwszy tekst.";
    private const string OtherText = "Cudzy tekst.";
    private const string TypedText = "Mój tekst.";
    private const string RowId = OneRowTranslationSystem.RowId;

    private const string StaleMessage =
        "Ktoś zapisał ten wiersz po tym, jak go otwarto. Poniżej jest tekst, który jest w nim teraz. "
        + "Twój tekst został w polu: jeśli nadal chcesz go zapisać, kliknij „Zapisz” jeszcze raz.";

    private const string NotReadMessage =
        "Ktoś zapisał ten wiersz po tym, jak go otwarto, ale nie udało się wczytać jego tekstu. "
        + "Twój tekst został w polu. Kliknij „Zapisz”, aby spróbować jeszcze raz.";

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_TheList_CarriesTheTagOfEachRowsShownTextInItsForm()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = null };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync("/translations");

        // Assert
        string page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        InlineTextTagField().Matches(page).Select(field => field.Groups["tag"].Value)
            .ShouldBe([OneRowTranslationSystem.TagOf("Wiersz powyżej."), OneRowTranslationSystem.TagOf(null)]);
    }

    [Fact]
    public async Task Post_InlineSave_WhenSomeoneSavedAfterTheListWasShown_ShowsTheirTextAndTheTypedOneInTheOpenRow()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));

        // Assert: the save names the text the list showed, although the fresh row already has another one.
        string frame = LastFrame(await posted.Content.ReadAsStringAsync());
        translationSystem.Saves.ShouldBe([new SentText(TypedText, OneRowTranslationSystem.TagOf(FirstText))]);
        translationSystem.RowReads.ShouldBe(1);
        string row = RowOf(frame);
        row.ShouldContain("""<details class="inline-edit" open""");
        row.ShouldContain(StaleMessage);
        CurrentRowText().Match(row).Groups["text"].Value.ShouldBe(OtherText);
        InlineTextarea().Match(row).Groups["text"].Value.ShouldBe(TypedText);
        InlineTextTagField().Match(row).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
        frame.ShouldNotContain("inline-recovery");
    }

    [Fact]
    public async Task Post_InlineSave_ASecondTimeWithTheTagOfTheRefusal_SavesTheTypedText()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        using HttpResponseMessage refused = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));
        string row = RowOf(LastFrame(await refused.Content.ReadAsStringAsync()));
        string tagOnThePage = InlineTextTagField().Match(row).Groups["tag"].Value;

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, tagOnThePage));

        // Assert
        (await posted.Content.ReadAsStringAsync()).ShouldNotContain("Teraz w wierszu:");
        translationSystem.ShownText.ShouldBe(TypedText);
    }

    [Fact]
    public async Task Post_InlineSave_OnAnApprovedRowWithAWaitingText_ShowsTheTextThatWaits()
    {
        // Arrange: the live text did not change, so only the waiting one is news to the translator.
        OneRowTranslationSystem translationSystem = new() { LiveText = FirstText, ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));

        // Assert
        string row = RowOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        CurrentRowText().Match(row).Groups["text"].Value.ShouldBe(OtherText);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Post_InlineSave_RefusedForANewTextWhenTheListHasNoSuchRow_ShowsBothTextsInTheRecoveryForm(
        bool listHasTheRow, bool listLoads)
    {
        // Arrange: the other person's save took the row out of "Nieprzetłumaczone", or the list does not load.
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = OtherText, ListHasTheRow = listHasTheRow, ListLoads = listLoads
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(null)));

        // Assert: the message names the button „Zapisz”, so the form shows that one.
        string recovery = RecoveryOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        recovery.ShouldContain(StaleMessage);
        CurrentRowText().Match(recovery).Groups["text"].Value.ShouldBe(OtherText);
        InlineTextarea().Match(recovery).Groups["text"].Value.ShouldBe(TypedText);
        InlineTextTagField().Match(recovery).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
        SubmitButton().Matches(recovery).Select(button => button.Groups["label"].Value).ShouldBe(["Zapisz"]);
        recovery.ShouldNotContain("Tekstu nie zapisano.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Post_InlineSave_WhenTheNewTextCannotBeRead_SaysSoAndKeepsTheTagTheFormPosted(bool listHasTheRow)
    {
        // Arrange: someone saves after the row was read for this post, and the second read fails.
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = FirstText,
            SavedByAnotherPersonBeforeTheWrite = OtherText,
            RowLoadsAfterAWrite = false,
            ListHasTheRow = listHasTheRow
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));

        // Assert
        string frame = LastFrame(await posted.Content.ReadAsStringAsync());
        string form = listHasTheRow ? RowOf(frame) : RecoveryOf(frame);
        form.ShouldContain(NotReadMessage);
        form.ShouldNotContain("Teraz w wierszu:");
        InlineTextarea().Match(form).Groups["text"].Value.ShouldBe(TypedText);
        InlineTextTagField().Match(form).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(FirstText));
        SubmitButton().Matches(form).Select(button => button.Groups["label"].Value).ShouldBe(["Zapisz"]);
    }

    [Fact]
    public async Task Post_InlineSave_WhenSomeoneSavesWhileThePostRuns_ReadsTheRowAgainAndShowsTheirText()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = FirstText, SavedByAnotherPersonBeforeTheWrite = OtherText
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));

        // Assert
        string row = RowOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        CurrentRowText().Match(row).Groups["text"].Value.ShouldBe(OtherText);
        InlineTextTagField().Match(row).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Fact]
    public async Task Post_InlineSave_WhenTheRowTakesNoSaveAnyMoreByTheSecondRead_SaysSoAndKeepsTheTypedTextToCopy()
    {
        // Arrange: someone saves and an import removes the row while the post runs, so the list has no such row.
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = FirstText,
            SavedByAnotherPersonBeforeTheWrite = OtherText,
            RowOffersItsSaveAfterAWrite = false,
            ListHasTheRow = false
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));

        // Assert: the text is there to copy, and nothing names a „Zapisz” button the form no longer has.
        string recovery = RecoveryOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        recovery.ShouldContain("odpowiadający mu tekst został usunięty z gry.");
        recovery.ShouldNotContain("kliknij „Zapisz”");
        recovery.ShouldNotContain("Teraz w wierszu:");
        InlineTextarea().Match(recovery).Groups["text"].Value.ShouldBe(TypedText);
        SubmitButton().IsMatch(recovery).ShouldBeFalse();
    }

    [Fact]
    public async Task Post_InlineSave_WhenOneMoreSaveLandsBeforeTheListIsRead_CarriesTheTagOfTheTextItShowsAsCurrent()
    {
        // Arrange: the row was read with the other text, and the list that is read later has a third one.
        const string newestText = "Trzeci tekst.";
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = OtherText, SavedByAnotherPersonBeforeTheWrite = newestText
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));

        // Assert: with the list's tag, the next press would replace a text the box never showed as current.
        string row = RowOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        row.ShouldContain(newestText);
        CurrentRowText().Match(row).Groups["text"].Value.ShouldBe(OtherText);
        InlineTextTagField().Match(row).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Post_InlineSave_RefusedForAnotherReason_KeepsTheTagTheFormPosted(bool listHasTheRow)
    {
        // Arrange: the fresh row shows a text the translator was never told about.
        OneRowTranslationSystem translationSystem = new()
        {
            ShownText = OtherText,
            Refusal = (HttpStatusCode.Conflict, "Db.ConcurrencyConflict"),
            ListHasTheRow = listHasTheRow
        };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, TypedText, OneRowTranslationSystem.TagOf(FirstText)));

        // Assert
        string frame = LastFrame(await posted.Content.ReadAsStringAsync());
        string form = listHasTheRow ? RowOf(frame) : RecoveryOf(frame);
        InlineTextTagField().Match(form).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(FirstText));
        form.ShouldNotContain("Teraz w wierszu:");
        SubmitButton().Matches(form).Select(button => button.Groups["label"].Value)
            .ShouldBe([listHasTheRow ? "Zapisz" : "Zapisz ponownie"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Post_InlineSave_ThatStopsOnASlip_KeepsTheTagTheFormPosted(bool listHasTheRow)
    {
        // Arrange: no full stop, so nothing is sent (#1571).
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText, ListHasTheRow = listHasTheRow };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, "Mój tekst", OneRowTranslationSystem.TagOf(FirstText)));

        // Assert
        translationSystem.Saves.ShouldBeEmpty();
        string frame = LastFrame(await posted.Content.ReadAsStringAsync());
        InlineTextTagField().Match(listHasTheRow ? RowOf(frame) : RecoveryOf(frame)).Groups["tag"].Value
            .ShouldBe(OneRowTranslationSystem.TagOf(FirstText));
    }

    [Fact]
    public async Task Post_InlineSaveAnyway_RefusedForANewText_ShowsTheSlipsAndNoMimoTo()
    {
        // Arrange: as after any refused save, the next press checks the slips again (#1571).
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            SavePost(antiforgeryToken, "Mój tekst", OneRowTranslationSystem.TagOf(FirstText), saveAction: "anyway"));

        // Assert
        string row = RowOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        row.ShouldContain(StaleMessage);
        row.ShouldContain("Inny znak na końcu niż w angielskim");
        row.ShouldNotContain("Zapisz mimo to");
    }

    [Fact]
    public async Task Post_InlineSave_FromAFormWithNoTagField_ShowsTheCurrentTextAndCarriesItsTag()
    {
        // Arrange: a list drawn before the form had the field.
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, tag: null));

        // Assert
        translationSystem.Saves.ShouldBe([new SentText(TypedText, null)]);
        string row = RowOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        row.ShouldContain("Nie wiadomo, czy ktoś zapisał ten wiersz po tym, jak go otwarto.");
        CurrentRowText().Match(row).Groups["text"].Value.ShouldBe(OtherText);
        InlineTextTagField().Match(row).Groups["tag"].Value.ShouldBe(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Post_InlineSave_WithNoTagThatStopsOnASlip_DoesNotCarryTheFreshRowsTag(bool listHasTheRow)
    {
        // Arrange: a list drawn before the form had the field. No full stop, so nothing is sent (#1571).
        OneRowTranslationSystem translationSystem = new() { ShownText = OtherText, ListHasTheRow = listHasTheRow };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Mój tekst", tag: null));

        // Assert: with that tag, „Zapisz mimo to” would replace a text the stop never named.
        string frame = LastFrame(await posted.Content.ReadAsStringAsync());
        string form = listHasTheRow ? RowOf(frame) : RecoveryOf(frame);
        form.ShouldContain("Zapisz mimo to");
        form.ShouldNotContain(OneRowTranslationSystem.TagOf(OtherText));
    }

    [Fact]
    public async Task Post_InlineSave_WithNoTagOnARowWithNoText_ShowsADashAsItsText()
    {
        // Arrange
        OneRowTranslationSystem translationSystem = new() { ShownText = null };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, TypedText, tag: null));

        // Assert
        string row = RowOf(LastFrame(await posted.Content.ReadAsStringAsync()));
        CurrentRowText().Match(row).Groups["text"].Value.ShouldBe("—");
    }

    public TranslationListStaleSaveTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<input type="hidden" name="InlineTextTag" value="(?<tag>"[^"]*"|)""")]
    private static partial Regex InlineTextTagField();

    [GeneratedRegex("""<textarea id="inline-text-[^>]*>(?<text>[^<]*)</textarea>""")]
    private static partial Regex InlineTextarea();

    [GeneratedRegex("""<button type="submit" class="btn btn-primary btn-sm"[^>]*>(?<label>[^<]*)</button>""")]
    private static partial Regex SubmitButton();

    [GeneratedRegex("""<p>Teraz w wierszu:</p>\s*<div class="editor-source">(?<text>[^<]*)</div>""")]
    private static partial Regex CurrentRowText();

    [GeneratedRegex($"""<tr id="row-{RowId}".*?</tr>""", RegexOptions.Singleline)]
    private static partial Regex Row();

    [GeneratedRegex($"""<div class="inline-recovery" id="row-{RowId}">.*?</form>""", RegexOptions.Singleline)]
    private static partial Regex Recovery();

    [GeneratedRegex("""<template blazor-component-id="[^"]*">(?<frame>.*?)</template>""", RegexOptions.Singleline)]
    private static partial Regex StreamedFrame();

    private static string RowOf(string frame) =>
        Row().Match(frame) is { Success: true } row
            ? row.Value
            : throw new InvalidOperationException("The list does not hold the row.");

    private static string RecoveryOf(string frame) =>
        Recovery().Match(frame) is { Success: true } recovery
            ? recovery.Value
            : throw new InvalidOperationException("The page drew no recovery form.");

    /// <summary>The last streamed render of the page's content, after the save ended.</summary>
    private static string LastFrame(string page) =>
        WebUtility.HtmlDecode(StreamedFrame().Matches(page)
            .Select(frame => frame.Groups["frame"].Value)
            .LastOrDefault(frame => frame.Contains("content-wrap", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The page streamed no update of its content."));

    private static HttpRequestMessage SavePost(string antiforgeryToken, string typed, string? tag, string? saveAction = null)
    {
        Dictionary<string, string> fields = new()
        {
            ["_handler"] = $"inline-save-{RowId}",
            ["__RequestVerificationToken"] = antiforgeryToken,
            ["InlineFileId"] = OneRowTranslationSystem.FileId.ToString(CultureInfo.InvariantCulture),
            ["InlineGossipId"] = OneRowTranslationSystem.GossipId.ToString(CultureInfo.InvariantCulture),
            ["InlineSavedAfter"] = OneRowTranslationSystem.AboveId,
            ["InlineSourceText"] = OneRowTranslationSystem.SourceText,
            ["InlineText"] = typed
        };
        if (tag is not null)
        {
            fields["InlineTextTag"] = tag;
        }

        if (saveAction is not null)
        {
            fields["InlineSaveAction"] = saveAction;
        }

        return new HttpRequestMessage(HttpMethod.Post, "/translations") { Content = new FormUrlEncodedContent(fields) };
    }
}

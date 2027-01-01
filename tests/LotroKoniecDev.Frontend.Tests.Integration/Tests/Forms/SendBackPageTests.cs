using System.Net;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// The send-back view of the translation list (#1345): which texts get a field, what one press sends, and that no
/// typed reason is lost whatever the answer is.
/// </summary>
public sealed partial class SendBackPageTests : IClassFixture<ProductionFrontendFactory>
{
    private const string PagePath = "/translations/send-back";

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_ShouldDrawAReasonFieldOnlyUnderTheTextsTheAccountMaySendBack()
    {
        // Arrange
        TranslationListItemResponse waiting = SendBackTranslationSystem.Waiting(1, "Wysoki elf");
        SendBackTranslationSystem api = new()
        {
            Rows =
            [
                waiting,
                SendBackTranslationSystem.Row(2, "Mój własny", TranslationStatus.Draft),
                SendBackTranslationSystem.Row(3, null, TranslationStatus.Untranslated) with
                {
                    RejectedAt = new DateTimeOffset(2026, 12, 30, 13, 5, 0, TimeSpan.Zero)
                }
            ]
        };

        // Act
        string page = await GetAsync(api, PagePath);

        // Assert
        ReasonField().Matches(page).Select(field => field.Groups["text"].Value)
            .ShouldBe([waiting.ProposalToApprove!.Id.Value.ToString()]);
        page.ShouldContain("Wysoki elf");
        page.ShouldContain("Mój własny");
        page.ShouldContain("Odrzucone");
        page.ShouldContain("odesłano 2026-12-30 14:05 czasu polskiego");
        page.ShouldNotContain("type=\"checkbox\" name=\"SelectedRows");
        page.ShouldNotContain("Przejście na inną stronę listy kasuje wpisane powody.");
    }

    [Fact]
    public async Task Get_ByAnAccountThatMaySendNothingBack_ShouldSaySoAndDrawNoForm()
    {
        // Arrange
        SendBackTranslationSystem api = new()
        {
            OffersTheBulkReject = false,
            Rows = [SendBackTranslationSystem.Row(1, "Wysoki elf", TranslationStatus.Draft)]
        };

        // Act
        string page = await GetAsync(api, PagePath);

        // Assert
        page.ShouldContain("Twoje konto nie może odsyłać tekstów.");
        page.ShouldNotContain("Odeślij z powodem");
    }

    [Fact]
    public async Task Get_WithNothingToSendBackOnThePage_ShouldSaySoAndStillShowTheRows()
    {
        // Arrange
        SendBackTranslationSystem api = new()
        {
            Rows = [SendBackTranslationSystem.Row(1, "W grze", TranslationStatus.Approved)]
        };

        // Act
        string page = await GetAsync(api, PagePath);

        // Assert
        page.ShouldContain("Na tej stronie listy nie ma tekstu, który możesz odesłać.");
        page.ShouldContain("W grze");
        page.ShouldNotContain("Odeślij z powodem");
    }

    [Fact]
    public async Task Get_OneOfManyPages_ShouldWarnThatAnotherPageDropsTheReasons()
    {
        // Arrange
        SendBackTranslationSystem api = new() { Rows = [SendBackTranslationSystem.Waiting(1, "Wysoki elf")], TotalPages = 3 };

        // Act
        string page = await GetAsync(api, $"{PagePath}?status=Draft");

        // Assert
        page.ShouldContain("Przejście na inną stronę listy kasuje wpisane powody.");
        page.ShouldContain($"href=\"{PagePath}?page=2&status=Draft\"");
    }

    [Fact]
    public async Task Post_ShouldSendOnlyTheTextsWithAReasonEachWithItsOwnAndRedirectWithTheCounts()
    {
        // Arrange
        TranslationListItemResponse first = SendBackTranslationSystem.Waiting(1, "Wysoki elf");
        TranslationListItemResponse second = SendBackTranslationSystem.Waiting(2, "Dobry tekst");
        TranslationListItemResponse third = SendBackTranslationSystem.Waiting(3, "Topór");
        SendBackTranslationSystem api = new()
        {
            Rows = [first, second, third],
            BulkAnswer = _ => StubAnswers.HateoasJson(new BulkRejectTranslationProposalsResponse(2, 1, 1, 0))
        };

        // Act
        using HttpResponseMessage posted = await PostAsync(
            api, $"{PagePath}?page=2&status=Draft", (first, "Ustalony termin"), (second, "  "), (third, "Literówka"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString
            .ShouldEndWith($"{PagePath}?page=2&status=Draft&rejected=1&skipped=1&skippedOwn=0");
        api.BulkRejects.ShouldHaveSingleItem().Items.ShouldBe(
        [
            new BulkRejectTranslationProposalItem(first.Id.Value, first.ProposalToApprove!.Id.Value, "Ustalony termin"),
            new BulkRejectTranslationProposalItem(third.Id.Value, third.ProposalToApprove!.Id.Value, "Literówka")
        ]);
    }

    [Fact]
    public async Task Post_WithNoReasonTyped_ShouldSendNothingAndShowTheListAgain()
    {
        // Arrange
        TranslationListItemResponse row = SendBackTranslationSystem.Waiting(1, "Wysoki elf");
        SendBackTranslationSystem api = new() { Rows = [row] };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, PagePath, (row, ""));

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("Wpisz powód przy co najmniej jednym tekście.");
        page.ShouldContain("Wysoki elf");
        api.BulkRejects.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "Db.ConcurrencyConflict",
        "Ktoś zmienił w tej chwili jeden z tekstów, więc niczego nie odesłano.")]
    [InlineData(HttpStatusCode.BadRequest, "TranslationProposalEntity.RejectionReason.LongerThanAllowed",
        "Powód odesłania może mieć najwyżej 1000 znaków. Niczego nie odesłano.")]
    public async Task Post_ThatTheApiRefuses_ShouldKeepEachTypedReasonOnceAndShowNoOtherRow(
        HttpStatusCode status, string code, string sentence)
    {
        // Arrange
        TranslationListItemResponse first = SendBackTranslationSystem.Waiting(1, "Wysoki elf");
        TranslationListItemResponse other = SendBackTranslationSystem.Waiting(2, "Dobry tekst");
        SendBackTranslationSystem api = new()
        {
            Rows = [first, other],
            BulkAnswer = _ => OneCatalogEntryTranslationSystem.Refused(status, code)
        };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, PagePath, (first, "Ustalony <termin>"), (other, ""));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await PageOfAsync(posted);
        page.ShouldContain(sentence);
        Match field = ReasonField().Matches(page).ShouldHaveSingleItem();
        field.Groups["text"].Value.ShouldBe(first.ProposalToApprove!.Id.Value.ToString());
        field.Groups["reason"].Value.ShouldBe("Ustalony <termin>");
        page.ShouldContain($"FileId {SendBackTranslationSystem.FileId}, GossipId 1");
        page.ShouldContain($"href=\"/editor/{first.Id.Value}\"");
        page.ShouldContain("Wczytaj listę jeszcze raz");
        page.ShouldNotContain("Dobry tekst");
        page.ShouldNotContain("Nie wiadomo, czy teksty odesłano.");
    }

    [Fact]
    public async Task Post_WhoseOutcomeIsUnknown_ShouldSaySoAndKeepTheReasons()
    {
        // Arrange
        TranslationListItemResponse row = SendBackTranslationSystem.Waiting(1, "Wysoki elf");
        SendBackTranslationSystem api = new()
        {
            Rows = [row],
            BulkAnswer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, PagePath, (row, "Ustalony termin"));

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("Nie wiadomo, czy teksty odesłano. Przy ponownej próbie już odesłane zostaną pominięte.");
        ReasonField().Matches(page).ShouldHaveSingleItem().Groups["reason"].Value.ShouldBe("Ustalony termin");
    }

    [Fact]
    public async Task Post_WhileTheListCannotLoad_ShouldSendNothingAndKeepTheReasons()
    {
        // Arrange: only the list has the address of the send-back.
        TranslationListItemResponse row = SendBackTranslationSystem.Waiting(1, "Wysoki elf");
        SendBackTranslationSystem api = new() { ListLoads = false };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, PagePath, (row, "Ustalony termin"));

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain(SendBackTranslationSystem.ServiceUnavailableMessage);
        page.ShouldContain("Niczego nie odesłano. Wpisane powody są poniżej.");
        ReasonField().Matches(page).ShouldHaveSingleItem().Groups["reason"].Value.ShouldBe("Ustalony termin");
        api.BulkRejects.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_AfterTheAccountLostItsRole_ShouldSendNothingAndKeepTheReasons()
    {
        // Arrange
        TranslationListItemResponse row = SendBackTranslationSystem.Waiting(1, "Wysoki elf");
        SendBackTranslationSystem api = new() { OffersTheBulkReject = false, Rows = [row] };

        // Act
        using HttpResponseMessage posted = await PostAsync(api, PagePath, (row, "Ustalony termin"));

        // Assert
        string page = await PageOfAsync(posted);
        page.ShouldContain("Serwer nie pozwala teraz temu kontu odsyłać tekstów.");
        ReasonField().Matches(page).ShouldHaveSingleItem().Groups["reason"].Value.ShouldBe("Ustalony termin");
        api.BulkRejects.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_AfterABatchOfRepeats_ShouldSayThatTheFirstReasonStays()
    {
        // Arrange: the website sends a lost request again by itself, and then every text is skipped.
        SendBackTranslationSystem api = new() { Rows = [SendBackTranslationSystem.Waiting(1, "Wysoki elf")] };

        // Act
        string page = await GetAsync(api, $"{PagePath}?page=1&rejected=0&skipped=3&skippedOwn=1");

        // Assert
        page.ShouldContain("Nie odesłano żadnego tłumaczenia. Pominięto 3, w tym własne: 1.");
        page.ShouldContain("Jeśli tekst odesłano już wcześniej, zostaje powód, który wtedy zapisano.");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task TheResult_WhenTheListCannotLoadAfterTheRedirect_ShouldShowOnAGetOnly(bool onAPost, bool shown)
    {
        // Arrange
        SendBackTranslationSystem api = new() { ListLoads = false };
        string address = $"{PagePath}?page=1&rejected=2&skipped=0&skippedOwn=0";

        // Act
        string page;
        if (onAPost)
        {
            using HttpResponseMessage posted = await PostAsync(api, address);
            page = await PageOfAsync(posted);
        }
        else
        {
            page = await GetAsync(api, address);
        }

        // Assert
        page.ShouldContain(SendBackTranslationSystem.ServiceUnavailableMessage);
        page.Contains("Odesłano 2 tłumaczenia.", StringComparison.Ordinal).ShouldBe(shown);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheList_ShouldLinkToItsSendBackViewOnlyForAnAccountThatMaySendBack(bool offered)
    {
        // Arrange
        SendBackTranslationSystem api = new()
        {
            OffersTheBulkReject = offered,
            Rows = [SendBackTranslationSystem.Waiting(1, "Wysoki elf")]
        };

        // Act
        string page = await GetAsync(api, "/translations?page=2&status=Draft&mine=true");

        // Assert
        page.Contains($"href=\"{PagePath}?page=2&status=Draft&mine=true\"", StringComparison.Ordinal).ShouldBe(offered);
    }

    public SendBackPageTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<textarea id="reason-(?<text>[^"]+)" name="Reasons\[[^\]]+\]"[^>]*maxlength="1000"[^>]*>(?<reason>.*?)</textarea>""", RegexOptions.Singleline)]
    private static partial Regex ReasonField();

    /// <summary>A browser shows a line break between two words as a space.</summary>
    [GeneratedRegex("""\s+""")]
    private static partial Regex WhiteSpace();

    private async Task<string> GetAsync(SendBackTranslationSystem api, string address)
    {
        using WebApplicationFactory<Program> host = api.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        using HttpResponseMessage response = await browser.GetAsync(address);

        return await PageOfAsync(response);
    }

    private async Task<HttpResponseMessage> PostAsync(
        SendBackTranslationSystem api,
        string address,
        params (TranslationListItemResponse Row, string Reason)[] reasons)
    {
        using WebApplicationFactory<Program> host = api.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        List<KeyValuePair<string, string>> fields =
        [
            new("_handler", "bulk-reject"),
            new("__RequestVerificationToken", await browser.ReadAntiforgeryTokenAsync("/terms"))
        ];
        foreach ((TranslationListItemResponse row, string reason) in reasons)
        {
            Guid text = row.ProposalToApprove!.Id.Value;
            fields.Add(new($"RowIds[{text}]", row.Id.Value.ToString()));
            fields.Add(new($"RowNames[{text}]", $"FileId {row.FileId}, GossipId {row.GossipId}"));
            fields.Add(new($"Reasons[{text}]", reason));
        }

        HttpResponseMessage response = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new FormUrlEncodedContent(fields)
        });
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private static async Task<string> PageOfAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return WhiteSpace().Replace(WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()), " ");
    }
}

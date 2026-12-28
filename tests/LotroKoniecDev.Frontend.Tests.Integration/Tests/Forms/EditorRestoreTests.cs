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
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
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
/// The editor's history and its restore button (#50, spec 0014): what each post sends, in which order the page
/// asks the translation API, and what it says when nothing was put back.
/// </summary>
public sealed class EditorRestoreTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string EditorPath = $"/editor/{RowId}";
    private const string OlderPolish = "Topór bojowy";
    private const string LivePolish = "Topór wojenny";

    /// <summary>What the posted page showed. The row read on the post has a later time.</summary>
    private const string PageShowedAt = "2026-12-20T12:30:15.1234560+00:00";

    private const string RowRead = "GET row";
    private const string PanelRead = "GET panel";
    private const string HistoryRead = "GET history";
    private const string ApproveWrite = "POST approve";
    private const string UpsertWrite = "PUT upsert";
    private const string FillWrite = "POST fill";

    private const string StaleSentence = "Tłumaczenie zmieniło się po wczytaniu strony, więc niczego nie przywrócono.";
    private const string HistoryUnavailableSentence = "Nie udało się wczytać historii tego wiersza, więc niczego nie przywrócono.";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private static readonly DateTimeOffset RowUpdatedAt = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid OlderProposalId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5b7");
    private static readonly Guid LiveProposalId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5b8");

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_LoadsTheRowThePanelAndTheHistoryAndDrawsTheRestoreButton()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(EditorPath);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await PageOfAsync(response);
        page.ShouldContain("Historia tłumaczenia");
        page.ShouldContain(OlderPolish);
        page.ShouldContain($"value=\"{OlderProposalId}\"");
        translationSystem.Requests.ShouldBe([RowRead, PanelRead, HistoryRead]);
    }

    [Fact]
    public async Task Get_WithAnEntryOfAKindItDoesNotKnow_ShowsItAsAPlainLineBesideTheOthers()
    {
        // Arrange: a newer API, whose entry also carries a value no enum of this website has.
        StubTranslationSystem translationSystem = new()
        {
            RawHistory = $$"""
                {
                  "items": [
                    {
                      "kind": "status-change",
                      "createdAt": "2026-12-22T23:05:00+00:00",
                      "author": { "id": "0193c4a1-2b3c-7d4e-8f50-61728394a5f1", "displayName": "Admin Artur" },
                      "statusChange": { "status": "ABrandNewStatus" }
                    },
                    {
                      "kind": "proposal",
                      "createdAt": "2026-12-20T12:30:00+00:00",
                      "author": { "id": "0193c4a1-2b3c-7d4e-8f50-61728394a5f2", "displayName": "Frodo" },
                      "proposal": {
                        "id": "{{OlderProposalId}}", "text": "{{OlderPolish}}", "origin": "Save", "outcome": "Replaced", "isLive": false
                      }
                    }
                  ],
                  "page": 1, "pageSize": 20, "totalCount": 2, "totalPages": 1
                }
                """
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(EditorPath);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await PageOfAsync(response);
        page.ShouldContain("2026-12-23 00:05 czasu polskiego");
        page.ShouldContain("Inna zmiana wiersza: Admin Artur");
        page.ShouldContain(OlderPolish);
    }

    [Fact]
    public async Task Post_Restore_SendsTheVersionAndTheTimeThePageShowedAndRedirectsAsRestored()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert: the GET after the redirect loads the panel and the history, so a good post reads the history
        // once, for the address, and no panel.
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorPath}?restored=true");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead, ApproveWrite]);
        ApproveTranslationRequest sent = translationSystem.Approve.ShouldNotBeNull();
        sent.ProposalId.ShouldBe(OlderProposalId);
        sent.UpdatedAt.ShouldBe(DateTimeOffset.Parse(PageShowedAt, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Post_RestoreFromTheSecondPageOfTheHistory_ReadsThatPageAndGoesBackToTheNewestEntries()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RestorePost(antiforgeryToken, address: $"{EditorPath}?page=4&search=Frodo&historyPage=2"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString
            .ShouldEndWith($"{EditorPath}?page=4&search=Frodo&restored=true");
        translationSystem.HistoryQuery.ShouldBe("?page=2&pageSize=20");
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "TranslationEntity.StaleProposal", StaleSentence)]
    [InlineData(HttpStatusCode.BadRequest, "TranslationEntity.TranslatedText.PlaceholderCountMismatch",
        "Tej wersji nie można przywrócić, bo ma inną liczbę znaczników <--DO_NOT_TOUCH!--> niż obecny tekst angielski.")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "TranslationEntity.CannotApproveRemoved",
        "Tej wersji nie można przywrócić, bo odpowiadający jej tekst został usunięty z gry.")]
    [InlineData(HttpStatusCode.Conflict, "Db.ConcurrencyConflict", "Dane zostały w międzyczasie zmienione przez kogoś innego.")]
    public async Task Post_RestoreTheApiRefuses_SaysSoInItsOwnWordsBesideTheHistoryAndThePanel(
        HttpStatusCode status, string errorCode, string sentence)
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { ApproveRefusal = (status, errorCode) };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await PageOfAsync(posted);
        page.ShouldContain(sentence);
        page.ShouldNotContain("zatwierdź go ponownie");
        page.ShouldContain("Historia tłumaczenia");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead, ApproveWrite, PanelRead]);
    }

    [Fact]
    public async Task Post_RestoreTheApiRefuses_FromAnAddressWithTheRestoredFlag_ShowsNoOldConfirmation()
    {
        // Arrange: a second restore posts to the address the first one's redirect left, so the old flag must
        // not read as its answer.
        StubTranslationSystem translationSystem = new()
        {
            ApproveRefusal = (HttpStatusCode.Conflict, "TranslationEntity.StaleProposal")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RestorePost(antiforgeryToken, address: $"{EditorPath}?restored=true"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await PageOfAsync(posted);
        page.ShouldContain(StaleSentence);
        page.ShouldNotContain("Starszą wersję przywrócono");
    }

    [Fact]
    public async Task Post_RestoreWhileTheHistoryCannotBeRead_SendsNothingAndSaysWhy()
    {
        // Arrange: a 404 is not retried, so the history is asked for once.
        StubTranslationSystem translationSystem = new() { HistoryAnswer = HttpStatusCode.NotFound };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = await PageOfAsync(posted);
        page.ShouldContain(HistoryUnavailableSentence);
        page.ShouldNotContain(StaleSentence);
        page.ShouldNotContain("Odśwież stronę, aby spróbować ponownie.");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead, PanelRead]);
    }

    [Fact]
    public async Task Post_RestoreOnARowThatOffersNoHistory_SendsNothingAndSaysWhy()
    {
        // Arrange: the API of the previous release, during a deploy.
        StubTranslationSystem translationSystem = new() { RowHasHistory = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain(HistoryUnavailableSentence);
        translationSystem.Requests.ShouldBe([RowRead, PanelRead]);
    }

    [Theory]
    [InlineData(TranslationProposalOrigin.OlderVersionPutBack)]
    [InlineData(TranslationProposalOrigin.ApprovedAgain)]
    public async Task Post_RestoreAVersionThatIsBackAlready_RedirectsAsRestoredAndSendsNothing(TranslationProposalOrigin origin)
    {
        // Arrange: a second click, or another admin. The version may be on the history's next page by now.
        StubTranslationSystem translationSystem = new() { LiveOrigin = origin, LiveCopies = OlderProposalId, HistoryIsEmpty = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorPath}?restored=true");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead]);
    }

    [Theory]
    [InlineData(TranslationProposalOrigin.OlderVersionPutBack, TranslationStatus.NeedsReview)]
    [InlineData(TranslationProposalOrigin.IdenticalTextCopy, TranslationStatus.Approved)]
    public async Task Post_RestoreWhenTheLiveTextOnlyLooksLikeTheVersion_SendsTheRestore(
        TranslationProposalOrigin liveOrigin, TranslationStatus status)
    {
        // Arrange: a copy that an import took out of the game again, and a copy of another row's text.
        StubTranslationSystem translationSystem = new() { LiveOrigin = liveOrigin, LiveCopies = OlderProposalId, RowStatus = status };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead, ApproveWrite]);
    }

    [Theory]
    [InlineData(null, PageShowedAt)]
    [InlineData("0193c4a1-2b3c-7d4e-8f50-61728394a5ff", PageShowedAt)]
    [InlineData("0193c4a1-2b3c-7d4e-8f50-61728394a5b7", null)]
    [InlineData("0193c4a1-2b3c-7d4e-8f50-61728394a5b7", "wczoraj")]
    public async Task Post_RestoreAVersionThePageNoLongerHasOrWithNoReadableTime_SendsNothingAndSaysThePageIsStale(
        string? proposalId, string? updatedAt)
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RestorePost(antiforgeryToken, proposalId: proposalId, updatedAt: updatedAt));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain(StaleSentence);
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead, PanelRead]);
    }

    [Fact]
    public async Task Post_RestoreAVersionThatOffersNoRestoreAnyMore_SendsNothingAndSaysSo()
    {
        // Arrange: the row was removed from the game, or the caller lost the right to restore.
        StubTranslationSystem translationSystem = new() { OffersRestore = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain("Tej wersji nie można teraz przywrócić.");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead, PanelRead]);
    }

    [Theory]
    [InlineData("Waiting", "false")]
    [InlineData("Approved", "true")]
    public async Task Post_RestoreThatNamesATextTheApproveFormApproves_SendsNothingAndSaysItIsNotOffered(
        string outcome, string isLive)
    {
        // Arrange: a changed post. The waiting text and the live text of a row in "Do ponownego sprawdzenia" carry
        // an approve link too, and following it here would approve one of them as "restored".
        StubTranslationSystem translationSystem = new()
        {
            RowStatus = TranslationStatus.NeedsReview,
            RawHistory = $$"""
                {
                  "items": [
                    {
                      "kind": "proposal",
                      "createdAt": "2026-12-20T12:30:00+00:00",
                      "author": { "id": "0193c4a1-2b3c-7d4e-8f50-61728394a5f2", "displayName": "Frodo" },
                      "proposal": {
                        "id": "{{OlderProposalId}}", "text": "{{OlderPolish}}", "origin": "Save",
                        "outcome": "{{outcome}}", "isLive": {{isLive}},
                        "links": [
                          { "href": "{{TmsOrigin}}/advertised/translations/{{RowId}}/approve", "rel": "approve", "method": "POST" }
                        ]
                      }
                    }
                  ],
                  "page": 1, "pageSize": 20, "totalCount": 1, "totalPages": 1
                }
                """
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain("Tej wersji nie można teraz przywrócić.");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead, PanelRead]);
    }

    [Fact]
    public async Task Post_RestoreAVersionThatIsBackOnARowTheGameNoLongerHas_SaysItIsNotOfferedAndSendsNothing()
    {
        // Arrange: the version came back, and then an import removed the row, so it is in no game file.
        StubTranslationSystem translationSystem = new()
        {
            LiveOrigin = TranslationProposalOrigin.OlderVersionPutBack,
            LiveCopies = OlderProposalId,
            RowIsRemoved = true,
            OffersRestore = false
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RestorePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain("Tej wersji nie można teraz przywrócić.");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead]);
    }

    [Fact]
    public async Task Post_ApproveOfAProposalThatARestorePutBack_RedirectsAsApprovedAndSendsNothing()
    {
        // Arrange: an old page still offers "Zatwierdź" for a text that another admin put back meanwhile.
        StubTranslationSystem translationSystem = new()
        {
            LiveOrigin = TranslationProposalOrigin.OlderVersionPutBack,
            LiveCopies = OlderProposalId
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            EditorPath,
            antiforgeryToken,
            ("_handler", "approve-translation"),
            ("ProposalIdField", OlderProposalId.ToString()),
            ("UpdatedAtField", PageShowedAt)));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"{EditorPath}?approved=true");
        translationSystem.Requests.ShouldBe([RowRead]);
    }

    [Fact]
    public async Task Post_ApproveOfALiveProposalOnARowTheGameNoLongerHas_SaysNothingIsLeftToApproveAndSendsNothing()
    {
        // Arrange: a second click after an import removed the row. Its text is in no game file, so the page does
        // not confirm an approval.
        StubTranslationSystem translationSystem = new() { RowIsRemoved = true, OffersRestore = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            EditorPath,
            antiforgeryToken,
            ("_handler", "approve-translation"),
            ("ProposalIdField", LiveProposalId.ToString()),
            ("UpdatedAtField", PageShowedAt)));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain("Ten wiersz nie ma już nic do zatwierdzenia.");
        translationSystem.Requests.ShouldBe([RowRead, HistoryRead]);
    }

    [Fact]
    public async Task Post_SaveTheApiRefuses_LoadsThePanelAndTheHistoryAfterTheWrite()
    {
        // Arrange: the answer to a post is a page of its own, so it shows what a GET would (#1482).
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            FormPost($"{EditorPath}?historyPage=2", antiforgeryToken, ("_handler", "save-translation"), ("DraftField", "Krzepki topór")));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain("Historia tłumaczenia");
        translationSystem.Requests.ShouldBe([RowRead, UpsertWrite, PanelRead, HistoryRead]);
        translationSystem.HistoryQuery.ShouldBe("?page=2&pageSize=20");
    }

    [Fact]
    public async Task Post_FillTheApiRefuses_LoadsTheHistoryAlthoughItReadThePanelBeforeTheWrite()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            EditorPath,
            antiforgeryToken,
            ("_handler", "save-translation"),
            ("SaveAction", "fill-anyway"),
            ("DraftField", "Krzepki topór")));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PageOfAsync(posted)).ShouldContain("Historia tłumaczenia");
        translationSystem.Requests.ShouldBe([RowRead, PanelRead, FillWrite, HistoryRead]);
    }

    public EditorRestoreTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private static async Task<string> PageOfAsync(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    private static HttpRequestMessage RestorePost(
        string antiforgeryToken,
        string address = EditorPath,
        string? proposalId = "0193c4a1-2b3c-7d4e-8f50-61728394a5b7",
        string? updatedAt = PageShowedAt) =>
        FormPost(
            address,
            antiforgeryToken,
            ("_handler", "restore-translation"),
            ("RestoreProposalIdField", proposalId),
            ("RestoreUpdatedAtField", updatedAt));

    /// <summary>A field with a null value is left out of the post.</summary>
    private static HttpRequestMessage FormPost(string address, string antiforgeryToken, params (string Name, string? Value)[] fields) =>
        new(HttpMethod.Post, address)
        {
            Content = new FormUrlEncodedContent(fields
                .Prepend((Name: "__RequestVerificationToken", Value: antiforgeryToken))
                .Where(field => field.Value is not null)
                .Select(field => new KeyValuePair<string, string>(field.Name, field.Value!)))
        };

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

    /// <summary>
    /// An approved row with a live text and one older approved version, which offers its restore. Unless told
    /// otherwise, a restore is accepted, and a save and a fill are refused.
    /// </summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private static readonly string RowAddress = $"{TmsOrigin}/advertised/translations/{RowId}";
        private static readonly string PanelAddress = $"{RowAddress}/same-source-text";
        private static readonly string HistoryAddress = $"{RowAddress}/history";
        private static readonly string ApproveAddress = $"{RowAddress}/approve";
        private static readonly string UpsertAddress = $"{TmsOrigin}/advertised/upsert";
        private static readonly string FillAddress = $"{TmsOrigin}/advertised/fill";

        private readonly ConcurrentQueue<string> _requests = new();

        public TranslationStatus RowStatus { get; init; } = TranslationStatus.Approved;

        public bool RowHasHistory { get; init; } = true;

        /// <summary>A removed row loses its save link and its panel; its status and its live text stay.</summary>
        public bool RowIsRemoved { get; init; }

        public TranslationProposalOrigin LiveOrigin { get; init; } = TranslationProposalOrigin.Save;

        public Guid? LiveCopies { get; init; }

        public HttpStatusCode HistoryAnswer { get; init; } = HttpStatusCode.OK;

        public bool HistoryIsEmpty { get; init; }

        public string? RawHistory { get; init; }

        public bool OffersRestore { get; init; } = true;

        public (HttpStatusCode Status, string ErrorCode)? ApproveRefusal { get; init; }

        /// <summary>The calls of the page, in the order they came.</summary>
        public IReadOnlyList<string> Requests => [.. _requests];

        public ApproveTranslationRequest? Approve { get; private set; }

        public string? HistoryQuery { get; private set; }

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
                        new LinkDto($"{TmsOrigin}/advertised/translations", Rels.Translations, "GET"),

                        // The signed-in marker: without it the website takes the session for dead after this answer.
                        new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                    ]
                });
            }

            if (request.Method == HttpMethod.Get && address == RowAddress)
            {
                _requests.Enqueue(RowRead);
                return StubAnswers.HateoasJson(Row());
            }

            if (request.Method == HttpMethod.Get && address == PanelAddress)
            {
                _requests.Enqueue(PanelRead);
                return StubAnswers.HateoasJson(new SameSourceTextTranslationsResponse(
                    [], TotalCount: 0, HasConflictingTranslations: false, FillableIdenticalCount: 1, FillableWithOtherTextCount: 1)
                {
                    Links = [new LinkDto(FillAddress, Rels.FillIdentical, "POST")]
                });
            }

            if (request.Method == HttpMethod.Get && address == HistoryAddress)
            {
                _requests.Enqueue(HistoryRead);
                HistoryQuery = uri.Query;
                return HistoryAnswer != HttpStatusCode.OK
                    ? new HttpResponseMessage(HistoryAnswer)
                    : RawHistory is { } raw
                        ? new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(raw, Encoding.UTF8, MediaTypes.HateoasJson)
                        }
                        : StubAnswers.HateoasJson(History());
            }

            if (request.Method == HttpMethod.Post && address == ApproveAddress)
            {
                _requests.Enqueue(ApproveWrite);
                Approve = await request.Content!.ReadFromJsonAsync<ApproveTranslationRequest>(cancellationToken);
                return ApproveRefusal is { } refusal
                    ? Problem(refusal.Status, refusal.ErrorCode)
                    : new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Put && address == UpsertAddress)
            {
                _requests.Enqueue(UpsertWrite);
                return Problem(HttpStatusCode.BadRequest, "Translations.Validation");
            }

            if (request.Method == HttpMethod.Post && address == FillAddress)
            {
                _requests.Enqueue(FillWrite);
                return Problem(HttpStatusCode.BadRequest, "Translations.Validation");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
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

        private static TranslatorSummaryResponse Person(string displayName) => new(TranslatorId.Create(), displayName);

        private TranslationDetailResponse Row()
        {
            List<LinkDto> links = [];
            if (!RowIsRemoved)
            {
                links.Add(new LinkDto(UpsertAddress, Rels.Upsert, "PUT"));
                links.Add(new LinkDto(PanelAddress, Rels.SameSourceText, "GET"));
            }

            if (RowHasHistory)
            {
                links.Add(new LinkDto(HistoryAddress, Rels.History, "GET"));
            }

            return new TranslationDetailResponse(
                TranslationId.Create(Guid.Parse(RowId)),
                FileId: 620756992,
                GossipId: 1002,
                SourceText: "Stout-axe",
                ArgsOrder: null,
                ArgsId: null,
                TranslatedText: LivePolish,
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                RowStatus,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: RowUpdatedAt)
            {
                Links = links,
                LiveProposal = new TranslationProposalResponse(
                    TranslationProposalId.Create(LiveProposalId),
                    LivePolish,
                    Person("Bilbo"),
                    LiveOrigin,
                    LiveCopies is { } copied ? TranslationProposalId.Create(copied) : null,
                    TranslationProposalOutcome.Approved,
                    RowUpdatedAt,
                    Person("Gandalf"),
                    RowUpdatedAt)
            };
        }

        private PaginationResponse<TranslationHistoryEntryResponse> History() =>
            new()
            {
                Items = HistoryIsEmpty ? [] : [Entry(LiveProposalId, LivePolish, isLive: true), Entry(OlderProposalId, OlderPolish, isLive: false)],
                Page = 1,
                PageSize = 20,
                TotalCount = 2
            };

        private TranslationHistoryEntryResponse Entry(Guid id, string text, bool isLive) =>
            new(TranslationHistoryEntryKinds.Proposal, RowUpdatedAt, Person("Bilbo"))
            {
                Proposal = new TranslationHistoryProposalResponse(
                    TranslationProposalId.Create(id),
                    text,
                    TranslationProposalOrigin.Save,
                    CopiedFromProposalId: null,
                    CopiedFromCreatedAt: null,
                    TranslationProposalOutcome.Approved,
                    Person("Gandalf"),
                    RowUpdatedAt,
                    isLive)
                {
                    Links = !isLive && OffersRestore ? [new LinkDto(ApproveAddress, Rels.Approve, "POST")] : []
                }
            };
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

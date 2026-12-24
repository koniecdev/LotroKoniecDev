using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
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
/// The editor's answer to a save or an approve the translation API refuses still shows the panel of rows
/// with the same English (#1482). The answer to a post is a page of its own, so it must load the panel too.
/// A panel that keeps failing never stops a save (#1549).
/// </summary>
public sealed partial class EditorRefusedPostPanelTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string OtherRowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3302";
    private const int FileId = 620756992;
    private const long GossipId = 1002;
    private const string StoredPolish = "Topór wojenny";
    private const string TypedPolish = "Krzepki topór";
    private const string OtherRowPolish = "Krzepki Topornik";
    private const string PanelTitle = "Inne wiersze z tym samym tekstem";
    private const string RowRead = "GET row";
    private const string UpsertWrite = "PUT upsert";
    private const string PanelRead = "GET panel";

    /// <summary>The website's own number, which is internal to the Frontend: a breaker opens on no fewer calls.</summary>
    private const int BreakerMinimumThroughput = 10;

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private static readonly Uri UpsertHref = new($"{TmsOrigin}/advertised/upsert");
    private static readonly Uri RowHref = new($"{TmsOrigin}/advertised/translations/{RowId}");
    private static readonly Uri ApproveHref = new($"{TmsOrigin}/advertised/translations/{RowId}/approve");
    private static readonly Guid WaitingProposalId = Guid.Parse("0193c4a1-2b3c-7d4e-8f50-61728394a5b7");
    private static readonly Uri SameSourceTextHref = new($"{TmsOrigin}/advertised/translations/{RowId}/same-source-text");

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Post_SaveForm_WhenTheApiRefusesAnEmptyText_ShowsThePanelBesideTheErrorAndTheTypedText()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubTranslationSystem());
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, draft: string.Empty));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tłumaczenie nie może być puste i nie może przekraczać dozwolonej długości.");
        Match textarea = TranslatedTextarea().Match(page);
        textarea.Success.ShouldBeTrue();
        textarea.Groups["text"].Value.ShouldBe(string.Empty);
        page.ShouldContain(PanelTitle);
        page.ShouldContain(OtherRowPolish);
    }

    [Fact]
    public async Task Post_ApproveForm_WhenTheApiRefusesTheApprove_ShowsThePanelBesideTheError()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubTranslationSystem());
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ApprovePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Dane zostały w międzyczasie zmienione przez kogoś innego.");
        page.ShouldContain(PanelTitle);
        page.ShouldContain(OtherRowPolish);
    }

    [Fact]
    public async Task Post_ApproveForm_WhenTheApproveIsGood_RedirectsWithoutAskingForThePanel()
    {
        // Arrange: the GET after the redirect loads the panel, so a good post must not pay for it too.
        StubTranslationSystem translationSystem = new() { ApproveSucceeds = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(ApprovePost(antiforgeryToken));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Requests.ShouldBe([RowRead]);
    }

    [Fact]
    public async Task Post_SaveForm_WhenTheApiRefusesTheSave_AsksForThePanelOnlyAfterTheWrite()
    {
        // Arrange: a panel read before the write would delay it.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, draft: string.Empty));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        translationSystem.Requests.ShouldBe([RowRead, UpsertWrite, PanelRead]);
    }

    [Fact]
    public async Task Post_SaveForm_WhenTheSaveIsGood_RedirectsWithoutAskingForThePanel()
    {
        // Arrange: the GET after the redirect loads the panel, so a good post must not pay for it too.
        StubTranslationSystem translationSystem = new() { SaveSucceeds = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, draft: TypedPolish));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?saved=true");
        translationSystem.Requests.ShouldBe([RowRead, UpsertWrite]);
    }

    [Fact]
    public async Task Post_SaveForm_WhenThePanelFailsAndTheApiRefusesTheSave_ShowsThePanelNoticeBesideTheErrorAndTheTypedText()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { PanelAnswer = HttpStatusCode.ServiceUnavailable };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, draft: string.Empty));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tłumaczenie nie może być puste i nie może przekraczać dozwolonej długości.");
        page.ShouldContain("Nie udało się wczytać innych wierszy z tym samym tekstem angielskim.");
        Match textarea = TranslatedTextarea().Match(page);
        textarea.Success.ShouldBeTrue();
        textarea.Groups["text"].Value.ShouldBe(string.Empty);
        page.ShouldNotContain(PanelTitle);
    }

    [Fact]
    public async Task Post_SaveForm_WhenThePanelKeepsFailing_StillSavesTheText()
    {
        // Arrange: each view asks for the panel three times, so the fourth view opens the panel's own circuit breaker.
        StubTranslationSystem translationSystem = new()
        {
            PanelAnswer = HttpStatusCode.InternalServerError,
            SaveSucceeds = true
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        for (int view = 0; view < 4; view++)
        {
            await browser.LoadAsync($"/editor/{RowId}");
        }

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, draft: TypedPolish));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?saved=true");
        translationSystem.Requests.Count(request => request == PanelRead).ShouldBeGreaterThanOrEqualTo(BreakerMinimumThroughput);
    }

    public EditorRefusedPostPanelTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<textarea id="translated"[^>]*>\n(?<text>[^<]*)</textarea>""")]
    private static partial Regex TranslatedTextarea();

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

    private static HttpRequestMessage SavePost(string antiforgeryToken, string draft) =>
        new(HttpMethod.Post, $"/editor/{RowId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "save-translation",
                ["__RequestVerificationToken"] = antiforgeryToken,
                ["DraftField"] = draft
            })
        };

    private static HttpRequestMessage ApprovePost(string antiforgeryToken) =>
        new(HttpMethod.Post, $"/editor/{RowId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "approve-translation",
                ["ProposalIdField"] = WaitingProposalId.ToString(),
                ["UpdatedAtField"] = DateTimeOffset.UnixEpoch.ToString("O", CultureInfo.InvariantCulture),
                ["__RequestVerificationToken"] = antiforgeryToken
            })
        };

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
    /// The service document, the row and its panel answer. Unless told otherwise, every save is refused as
    /// the API refuses an empty text, and every approve as the API refuses one on a row that changed in the
    /// meantime.
    /// </summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> _requests = new();

        public HttpStatusCode PanelAnswer { get; init; } = HttpStatusCode.OK;

        public bool SaveSucceeds { get; init; }

        public bool ApproveSucceeds { get; init; }

        /// <summary>The calls to the row, the panel and the write, in the order they came.</summary>
        public IReadOnlyList<string> Requests => [.. _requests];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");
            Record(uri, request.Method);

            HttpResponseMessage response = uri switch
            {
                _ when uri.GetLeftPart(UriPartial.Path) == $"{TmsOrigin}/" => StubAnswers.HateoasJson(
                    new DiscoveryResponse("tms")
                    {
                        Links =
                        [
                            new LinkDto($"{TmsOrigin}/advertised/translations", Rels.Translations, "GET"),

                            // The signed-in marker: without it the website takes the session for dead after this answer.
                            new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                        ]
                    }),
                _ when uri == RowHref && request.Method == HttpMethod.Get => StubAnswers.HateoasJson(Row()),
                _ when uri == SameSourceTextHref && request.Method == HttpMethod.Get => PanelAnswer == HttpStatusCode.OK
                    ? StubAnswers.HateoasJson(Panel())
                    : new HttpResponseMessage(PanelAnswer),
                _ when uri == UpsertHref && request.Method == HttpMethod.Put => SaveSucceeds
                    ? StubAnswers.HateoasJson(Row())
                    : Problem(HttpStatusCode.BadRequest, "Translations.Validation"),
                _ when uri == ApproveHref && request.Method == HttpMethod.Post => ApproveSucceeds
                    ? new HttpResponseMessage(HttpStatusCode.NoContent)
                    : Problem(HttpStatusCode.Conflict, "Db.ConcurrencyConflict"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };

            return Task.FromResult(response);
        }

        private void Record(Uri uri, HttpMethod method)
        {
            string? call = uri switch
            {
                _ when uri == RowHref && method == HttpMethod.Get => RowRead,
                _ when uri == SameSourceTextHref && method == HttpMethod.Get => PanelRead,
                _ when uri == UpsertHref && method == HttpMethod.Put => UpsertWrite,
                _ => null
            };

            if (call is not null)
            {
                _requests.Enqueue(call);
            }
        }

        private static TranslationDetailResponse Row() =>
            new(
                TranslationId.Create(Guid.Parse(RowId)),
                FileId,
                GossipId,
                SourceText: "Stout-axe",
                ArgsOrder: null,
                ArgsId: null,
                TranslatedText: StoredPolish,
                PreviousSourceText: null,
                Submitter: null,
                Approver: null,
                TranslationStatus.Draft,
                CreatedAt: DateTimeOffset.UnixEpoch,
                UpdatedAt: DateTimeOffset.UnixEpoch)
            {
                Links =
                [
                    new LinkDto(UpsertHref.AbsoluteUri, Rels.Upsert, "PUT"),
                    new LinkDto(SameSourceTextHref.AbsoluteUri, Rels.SameSourceText, "GET")
                ],
                WaitingProposal = new TranslationProposalResponse(
                    TranslationProposalId.Create(WaitingProposalId),
                    StoredPolish,
                    new TranslatorSummaryResponse(TranslatorId.Create(), "Frodo"),
                    TranslationProposalOrigin.Save,
                    CopiedFromProposalId: null,
                    TranslationProposalOutcome.Waiting,
                    DateTimeOffset.UnixEpoch,
                    DecidedBy: null,
                    DecidedAt: null)
                {
                    Links = [new LinkDto(ApproveHref.AbsoluteUri, Rels.Approve, "POST")]
                }
            };

        private static SameSourceTextTranslationsResponse Panel() =>
            new(
                [
                    new SameSourceTextItemResponse(
                        TranslationId.Create(Guid.Parse(OtherRowId)),
                        FileId,
                        GossipId + 1,
                        OtherRowPolish,
                        TranslationStatus.Draft,
                        new TranslatorSummaryResponse(TranslatorId.Create(), "Gimli"))
                ],
                TotalCount: 1,
                HasConflictingTranslations: true);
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

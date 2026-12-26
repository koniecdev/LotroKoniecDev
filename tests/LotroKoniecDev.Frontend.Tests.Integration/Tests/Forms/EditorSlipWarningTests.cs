using System.Collections.Concurrent;
using System.Net;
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
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// The editor's slip warnings (#1489) on a posted save. „Zapisz” stops once on a text with slips and sends
/// nothing; „Zapisz mimo to” saves it as typed (#1571). After a refused save they follow the typed text, and
/// the line that names who saved the stored text hides while the field holds another text (#1544). bUnit
/// cannot show any of it: it never binds the posted form.
/// </summary>
public sealed partial class EditorSlipWarningTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string AuthOrigin = "https://auth.staging.invalid";
    private const string RowId = "3f2504e0-4f89-41d3-9a0c-0305e82c3302";
    private const int FileId = 620756992;
    private const long GossipId = 1003;

    /// <summary>The stored Polish matches this English on every point, so any slip on the page is the typed text's.</summary>
    private const string SourceText = "Hello.";
    private const string StoredTranslatedText = "Cześć.";

    private const string StopLine = "Tekst nie jest jeszcze zapisany. Popraw go albo zapisz mimo to.";
    private const string MissingTermWarning =
        "W angielskim jest termin „Shirriff”, a w tłumaczeniu brakuje ustalonego „Szeryf”.";
    private const string SaverLine = "Zapisane przez: Bilbo";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    /// <summary>A glossary term of the row's English, whose agreed Polish „Cześć.” and „Witaj.” do not have.</summary>
    private static readonly GlossaryTermResponse Shirriff = new(
        GlossaryEntryId.Create(), "Shirriff", "Szeryf", Note: null, OtherPolishForms: [], WarnsWhenMissing: true);

    private static readonly Uri UpsertHref = new($"{TmsOrigin}/advertised/upsert");
    private static readonly Uri RowHref = new($"{TmsOrigin}/advertised/translations/{RowId}");

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Post_SaveForm_WhenTheTypedTextHasSlips_SendsNoSaveAndStopsWithAWarning()
    {
        // Arrange: a space at both ends, a straight quote and no full stop.
        const string typed = " \"Cześć\" ";
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed));

        // Assert: a stop sends nothing, which only the stand-in API can show (#1571).
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Upserts.ShouldBeEmpty();
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe(typed);
        WarningStop().Match(page).Groups["line"].Value.ShouldBe(StopLine);
        page.IndexOf(StopLine, StringComparison.Ordinal)
            .ShouldBeLessThan(page.IndexOf("Na początku tłumaczenia jest spacja, a w angielskim nie ma.", StringComparison.Ordinal));
        page.ShouldContain("W tekstach gry nie ma znaku \".");
        SaveAnywayButton().IsMatch(page).ShouldBeTrue();
        page.ShouldNotContain("status-message status-error");
        page.ShouldNotContain("Tłumaczenie zapisano.");
    }

    [Fact]
    public async Task Post_SaveAnyway_WithSlips_SavesTheTextAsTypedAndRedirects()
    {
        // Arrange
        const string typed = " \"Cześć\" ";
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction: "save-anyway"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?saved=true");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest(typed)]);
    }

    [Fact]
    public async Task Post_SaveAnyway_AfterAStopOnAChoiceTheGameWouldDrop_SavesTheTextAsTypedOnce()
    {
        // Arrange: the English has no placeholder, so the game drops the whole choice (#1685).
        const string typed = "#1:{Powinieneś[m]|Powinnaś[f]} iść.";
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage stopped = await browser.SendAsync(SavePost(antiforgeryToken, typed));
        int savesAfterTheStop = translationSystem.Upserts.Count;
        using HttpResponseMessage saved = await browser.SendAsync(SavePost(antiforgeryToken, typed, saveAction: "save-anyway"));

        // Assert
        stopped.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await stopped.Content.ReadAsStringAsync());
        WarningStop().Match(page).Groups["line"].Value.ShouldBe(StopLine);
        page.ShouldContain("Gra usunie wybór, bo w tekście angielskim nie ma <--DO_NOT_TOUCH!-->: #1:{…}.");
        savesAfterTheStop.ShouldBe(0);
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest(typed)]);
    }

    [Fact]
    public async Task Post_SaveForm_WithoutTheAgreedPolishOfATerm_StopsOnceAndMimoToSavesIt()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            UpsertAnswer = HttpStatusCode.OK,
            RowAnswer = Row() with { GlossaryTerms = [Shirriff] }
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage stopped = await browser.SendAsync(SavePost(antiforgeryToken, "Witaj, stróżu."));
        int savesAfterTheStop = translationSystem.Upserts.Count;
        using HttpResponseMessage saved = await browser.SendAsync(SavePost(antiforgeryToken, "Witaj, stróżu.", saveAction: "save-anyway"));

        // Assert
        string page = WebUtility.HtmlDecode(await stopped.Content.ReadAsStringAsync());
        WarningStop().Match(page).Groups["line"].Value.ShouldBe(StopLine);
        page.ShouldContain(MissingTermWarning);
        page.ShouldContain("Terminy z glosariusza");
        savesAfterTheStop.ShouldBe(0);
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, stróżu.")]);
    }

    [Fact]
    public async Task Post_SaveForm_WithTheAgreedPolishOfATerm_SavesAtOnce()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            UpsertAnswer = HttpStatusCode.OK,
            RowAnswer = Row() with { GlossaryTerms = [Shirriff] }
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Witaj, szeryfie."));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Witaj, szeryfie.")]);
    }

    [Fact]
    public async Task Post_SaveForm_AfterAStopAndAFix_SavesTheFixedTextOnce()
    {
        // Arrange
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");
        using HttpResponseMessage stopped = await browser.SendAsync(SavePost(antiforgeryToken, "Cześć"));

        // Act: "Zapisz" again, after the translator added the full stop.
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Cześć."));

        // Assert
        stopped.StatusCode.ShouldBe(HttpStatusCode.OK);
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith($"/editor/{RowId}?saved=true");
        translationSystem.Upserts.ShouldBe([new SaveTranslatedTextRequest("Cześć.")]);
    }

    [Fact]
    public async Task Post_SaveAnyway_WhenTheApiRefusesTheSave_ShowsTheSlipsOfTheTypedTextAndNoMimoTo()
    {
        // Arrange: the refusal is the API's, not a stop, so the next press checks again (#1571).
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.Conflict };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Cześć ", saveAction: "save-anyway"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe("Cześć ");
        page.ShouldContain("Na końcu tłumaczenia jest spacja, a w angielskim nie ma.");
        page.ShouldContain("Inny znak na końcu niż w angielskim: w angielskim kropka (.), w tłumaczeniu brak znaku.");
        page.ShouldNotContain(StopLine);
        SaveAnywayButton().IsMatch(page).ShouldBeFalse();
        translationSystem.Upserts.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Post_SaveForm_WhenTheRowDoesNotLoad_GetsNoSlipStopAndSendsNoSave()
    {
        // Arrange: without the row the English is unknown, so there is nothing to check against (#1122), and
        // there is no save address either (#1588).
        StubTranslationSystem translationSystem = new() { UpsertAnswer = HttpStatusCode.OK, RowLoads = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Cześć "));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldNotContain(StopLine);
        page.ShouldContain("Cześć ");
        translationSystem.Upserts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Post_SaveForm_WhenTheApiRefusesAChangedText_DoesNotNameTheStoredTextsAuthorNextToIt()
    {
        // Arrange: the field holds the typed text, which Bilbo never saved (#1544).
        StubTranslationSystem translationSystem = new()
        {
            UpsertAnswer = HttpStatusCode.Conflict,
            RowAnswer = Row() with { Submitter = Bilbo() }
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Witaj."));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        TranslatedTextarea().Match(page).Groups["text"].Value.ShouldBe("Witaj.");
        translationSystem.Upserts.Count.ShouldBe(1);
        page.ShouldNotContain(SaverLine);
    }

    [Theory]
    [InlineData("Cześć")]
    [InlineData("Cześć\r\n")]
    public async Task Post_SaveForm_WhenTheStoredTextItselfStops_StillNamesItsAuthor(string typed)
    {
        // Arrange: the stored text has no full stop, so "Zapisz" on it unchanged stops on that slip. A trailing
        // Enter is trimmed as the save trims it, so the text is still the stored one.
        StubTranslationSystem translationSystem = new()
        {
            UpsertAnswer = HttpStatusCode.OK,
            RowAnswer = Row() with { TranslatedText = "Cześć", Submitter = Bilbo() }
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, typed));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        translationSystem.Upserts.ShouldBeEmpty();
        WarningStop().Match(page).Groups["line"].Value.ShouldBe(StopLine);
        page.ShouldContain(SaverLine);
    }

    [Fact]
    public async Task Post_SaveForm_WhenTheRowBecameReadOnly_StillNamesTheAuthorOfTheStoredText()
    {
        // Arrange: a read-only row shows its stored text on its own, and the refused typed text in a box below it.
        StubTranslationSystem translationSystem = new()
        {
            UpsertAnswer = HttpStatusCode.Conflict,
            RowAnswer = Row() with { Submitter = Bilbo(), Links = [] }
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(SavePost(antiforgeryToken, "Witaj."));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Tekst, którego nie zapisano");
        page.ShouldContain(SaverLine);
    }

    public EditorSlipWarningTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<textarea id="translated"[^>]*>\n(?<text>[^<]*)</textarea>""")]
    private static partial Regex TranslatedTextarea();

    [GeneratedRegex("""<button(?=[^>]*\bname="SaveAction")(?=[^>]*\bvalue="save-anyway")[^>]*>Zapisz mimo to</button>""")]
    private static partial Regex SaveAnywayButton();

    /// <summary>The stop's line inside a warning box, never an error box (#1571).</summary>
    [GeneratedRegex("""<div class="status-message status-warning slip-stop" role="alert">\s*<p>(?<line>[^<]*)</p>""")]
    private static partial Regex WarningStop();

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

    private static HttpRequestMessage SavePost(string antiforgeryToken, string draft, string? saveAction = null)
    {
        Dictionary<string, string> fields = new()
        {
            ["_handler"] = "save-translation",
            ["__RequestVerificationToken"] = antiforgeryToken,
            ["DraftField"] = draft
        };
        if (saveAction is not null)
        {
            fields["SaveAction"] = saveAction;
        }

        return new HttpRequestMessage(HttpMethod.Post, $"/editor/{RowId}") { Content = new FormUrlEncodedContent(fields) };
    }

    private static TranslatorSummaryResponse Bilbo() =>
        new(TranslatorId.Create(), "Bilbo");

    private static TranslationDetailResponse Row() =>
        new(
            TranslationId.Create(Guid.Parse(RowId)),
            FileId,
            GossipId,
            SourceText,
            ArgsOrder: null,
            ArgsId: null,
            StoredTranslatedText,
            PreviousSourceText: null,
            Submitter: null,
            Approver: null,
            TranslationStatus.Draft,
            CreatedAt: DateTimeOffset.UnixEpoch,
            UpdatedAt: DateTimeOffset.UnixEpoch)
        {
            Links = [new LinkDto(UpsertHref.AbsoluteUri, Rels.Upsert, "PUT")]
        };

    /// <summary>The service document and the row answer as the test sets, and so does the upsert.</summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<SaveTranslatedTextRequest> _upserts = new();

        public HttpStatusCode UpsertAnswer { get; init; } = HttpStatusCode.ServiceUnavailable;

        public bool RowLoads { get; init; } = true;

        public TranslationDetailResponse? RowAnswer { get; init; }

        public IReadOnlyList<SaveTranslatedTextRequest> Upserts => [.. _upserts];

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
                        new LinkDto($"{TmsOrigin}/advertised/translations", Rels.Translations, "GET"),

                        // The signed-in marker: without it the website takes the session for dead after this answer.
                        new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                    ]
                });
            }

            if (uri == RowHref && request.Method == HttpMethod.Get)
            {
                return RowLoads
                    ? StubAnswers.HateoasJson(RowAnswer ?? Row())
                    : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            if (uri == UpsertHref && request.Method == HttpMethod.Put)
            {
                SaveTranslatedTextRequest upsert = await request.Content.ShouldNotBeNull()
                    .ReadFromJsonAsync<SaveTranslatedTextRequest>(cancellationToken)
                    ?? throw new InvalidOperationException("An upsert with no body.");
                _upserts.Enqueue(upsert);
                return UpsertAnswer == HttpStatusCode.OK
                    ? StubAnswers.HateoasJson(Row())
                    : new HttpResponseMessage(UpsertAnswer);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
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

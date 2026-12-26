using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.GameVersions;

/// <summary>
/// #722: an admin corrects a wrong version number in a form the page draws only at the address that names
/// the row. bUnit cannot send a typed text field and never looks a posted form up by its name, so the real
/// host shows what reaches the API and what the admin sees after a refusal.
/// </summary>
public sealed partial class GameVersionsRenumberTests : IClassFixture<ProductionFrontendFactory>
{
    private const string TmsOrigin = "https://tms.staging.invalid";
    private const string MistypedVersionId = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string OtherVersionId = "6fa459ea-ee8a-3ca4-894e-db77e160355e";
    private const string RenumberUri = $"/game-versions?renumber={MistypedVersionId}";
    private const string RenumberFormName = "renumber-version";
    private const string RenumberedMessage = "Poprawiono numer wersji gry.";

    /// <summary>The Polish texts of the API answers used here (ApiProblemCopy).</summary>
    private const string NotHigherMessage =
        "Numer musi być wyższy niż numery wersji zarejestrowanych wcześniej. Jeśli któryś z nich jest błędny, popraw go najpierw.";
    private const string NotFoundMessage = "Nie znaleziono wskazanej wersji gry.";
    private const string ServiceUnavailableMessage = "Usługa jest chwilowo niedostępna. Spróbuj ponownie za chwilę.";

    /// <summary>The names ASP.NET Core gives the typed clients, which are internal to the Frontend.</summary>
    private const string TranslationSystemClientName = "ITranslationSystemClient";
    private const string AuthSystemClientName = "IAuthSystemClient";

    private static readonly Uri GameVersionsHref = new($"{TmsOrigin}/advertised/game-versions");
    private static readonly Uri RenumberHref = new($"{TmsOrigin}/advertised/renumber/{MistypedVersionId}");

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_TheRenumberAddress_DrawsTheFormWithTheCurrentNumberPostingBackToThatAddress()
    {
        // Arrange: the form sets no action, so Blazor writes the address it was drawn at. Only that address
        // draws the form again on the post.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        RenumberForm form = await ReadRenumberFormAsync(browser);

        // Assert
        new Uri(new Uri($"https://localhost{RenumberUri}"), form.Action).PathAndQuery.ShouldBe(RenumberUri);
        form.AntiforgeryToken.ShouldNotBeNullOrWhiteSpace();
        form.Number.ShouldBe("50");
        translationSystem.Writes.ShouldBe(0);
    }

    [Fact]
    public async Task Post_ANumberTheApiAccepts_PutsItOnceToTheAdvertisedHrefAndRedirects()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        RenumberForm form = await ReadRenumberFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RenumberPost(form.Action, form.AntiforgeryToken.ShouldNotBeNull(), " 49.2 "));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        posted.Headers.Location.ShouldNotBeNull().OriginalString.ShouldEndWith("/game-versions?renumbered=true");
        translationSystem.SentNumbers.ShouldBe(["49.2"]);
        translationSystem.Writes.ShouldBe(1);
    }

    [Fact]
    public async Task Get_TheRedirectAfterACorrection_ShowsTheConfirmationAndTheNewNumberAndSendsNothing()
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        RenumberForm form = await ReadRenumberFormAsync(browser);
        using HttpResponseMessage posted = await browser.SendAsync(
            RenumberPost(form.Action, form.AntiforgeryToken.ShouldNotBeNull(), "49.2"));
        Uri redirectedTo = posted.Headers.Location
            ?? throw new InvalidOperationException($"The correction answered {posted.StatusCode} with no redirect.");

        // Act
        using HttpResponseMessage redirected = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, redirectedTo));

        // Assert
        redirected.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await redirected.Content.ReadAsStringAsync());
        page.ShouldContain(RenumberedMessage);
        page.ShouldContain("<td class=\"mono\">49.2</td>");
        page.ShouldNotContain("id=\"corrected-version\"");
        translationSystem.Writes.ShouldBe(1);
    }

    [Fact]
    public async Task Post_ANumberTheApiRefuses_ShowsTheReasonInPolishAndKeepsTheFormWithTheTypedNumber()
    {
        // Arrange
        StubTranslationSystem translationSystem = new()
        {
            Refusal = (HttpStatusCode.UnprocessableEntity, "GameVersionEntity.NotHigherThanEarlierVersions")
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        RenumberForm form = await ReadRenumberFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RenumberPost(form.Action, form.AntiforgeryToken.ShouldNotBeNull(), "48.2"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(NotHigherMessage);
        page.ShouldContain("<td class=\"mono\">50</td>");
        page.ShouldNotContain(RenumberedMessage);
        ReadForm(page).ShouldNotBeNull().Number.ShouldBe("48.2");
        translationSystem.Writes.ShouldBe(1);
    }

    [Fact]
    public async Task Post_WhenTheNumberWasSavedButTheAnswerWasLost_ShowsTheErrorAndTheStoredNumber()
    {
        // Arrange: a correction can be saved although its answer never came (ADR-0089), so the page reads the
        // list again.
        StubTranslationSystem translationSystem = new() { LosesTheAnswerAfterSaving = true };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        RenumberForm form = await ReadRenumberFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RenumberPost(form.Action, form.AntiforgeryToken.ShouldNotBeNull(), "49.2"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(ServiceUnavailableMessage);
        page.ShouldContain("<td class=\"mono\">49.2</td>");
        page.ShouldNotContain("<td class=\"mono\">50</td>");
    }

    [Fact]
    public async Task Post_WhenAnotherAdminDeletedTheVersionMeanwhile_ShowsTheReasonAndTheListWithoutTheRow()
    {
        // Arrange: the row is there when the post starts and gone when the page reads the list again.
        StubTranslationSystem translationSystem = new()
        {
            Refusal = (HttpStatusCode.NotFound, "GameVersionEntity.NotFound"),
            RowGoesAwayOnTheWrite = true
        };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        RenumberForm form = await ReadRenumberFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RenumberPost(form.Action, form.AntiforgeryToken.ShouldNotBeNull(), "49.2"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain(NotFoundMessage);
        page.ShouldContain("<td class=\"mono\">48.7</td>");
        page.ShouldNotContain("<td class=\"mono\">50</td>");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Post_WithNoNumber_AsksForOneAndSendsNothing(string number)
    {
        // Arrange
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        RenumberForm form = await ReadRenumberFormAsync(browser);

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(
            RenumberPost(form.Action, form.AntiforgeryToken.ShouldNotBeNull(), number));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Podaj wersję gry.");
        ReadForm(page).ShouldNotBeNull();
        translationSystem.Writes.ShouldBe(0);
    }

    [Theory]
    [InlineData("/game-versions")]
    [InlineData("/game-versions?renumber=zzz")]
    [InlineData("/game-versions?renumber=1b4e28ba-2fa1-11d2-883f-0016d3cca427")]
    [InlineData($"/game-versions?renumber={OtherVersionId}")]
    public async Task Post_ToAnAddressThatDrawsNoForm_ShowsTheListAndSendsNothing(string pathAndQuery)
    {
        // Arrange: a stale tab, or a row with no renumber link (the last address).
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(RenumberPost(pathAndQuery, antiforgeryToken, "49.2"));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("<td class=\"mono\">50</td>");
        page.ShouldNotContain(RenumberedMessage);
        translationSystem.Writes.ShouldBe(0);
    }

    [Fact]
    public async Task Post_TheRegisterForm_WhenTheListNoLongerOffersIt_ShowsTheListAndSendsNothing()
    {
        // Arrange: the caller stopped being an admin after the page was drawn.
        StubTranslationSystem translationSystem = new() { OffersRegister = false };
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            "/game-versions",
            "register-version",
            antiforgeryToken,
            new Dictionary<string, string> { ["RegisterInput.Version"] = "51" }));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("<td class=\"mono\">50</td>");
        translationSystem.Writes.ShouldBe(0);
    }

    [Fact]
    public async Task Post_TheRegisterFormToTheRenumberedAddress_ShowsOnlyTheRegisterConfirmation()
    {
        // Arrange: the register posts to the address the correction's redirect left.
        StubTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = CreateHost(translationSystem);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        string antiforgeryToken = await browser.ReadAntiforgeryTokenAsync("/terms");

        // Act
        using HttpResponseMessage posted = await browser.SendAsync(FormPost(
            "/game-versions?renumbered=true",
            "register-version",
            antiforgeryToken,
            new Dictionary<string, string> { ["RegisterInput.Version"] = "51" }));

        // Assert
        posted.StatusCode.ShouldBe(HttpStatusCode.OK);
        string page = WebUtility.HtmlDecode(await posted.Content.ReadAsStringAsync());
        page.ShouldContain("Zarejestrowano wersję 51.");
        page.ShouldNotContain(RenumberedMessage);
    }

    public GameVersionsRenumberTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    [GeneratedRegex("""<form\b(?<attributes>[^>]*)>(?<body>.*?)</form>""", RegexOptions.Singleline)]
    private static partial Regex FormElement();

    [GeneratedRegex("""\baction="(?<action>[^"]*)""")]
    private static partial Regex ActionAttribute();

    [GeneratedRegex("""name="__RequestVerificationToken" value="(?<token>[^"]+)""")]
    private static partial Regex AntiforgeryTokenInput();

    [GeneratedRegex("""<input id="corrected-version"[^>]*\bvalue="(?<number>[^"]*)""")]
    private static partial Regex NumberInput();

    private static async Task<RenumberForm> ReadRenumberFormAsync(CookieJarBrowser browser)
    {
        using HttpResponseMessage response = await browser.GetAsync(RenumberUri);

        return ReadForm(await response.Content.ReadAsStringAsync())
            ?? throw new InvalidOperationException($"The renumber address answered {response.StatusCode} with no form.");
    }

    /// <summary>With no <c>action</c> a browser posts to the address it is on.</summary>
    private static RenumberForm? ReadForm(string page)
    {
        Match? form = FormElement().Matches(page)
            .FirstOrDefault(match => match.Groups["body"].Value.Contains("id=\"corrected-version\"", StringComparison.Ordinal));
        if (form is null)
        {
            return null;
        }

        Match action = ActionAttribute().Match(form.Groups["attributes"].Value);
        Match antiforgeryToken = AntiforgeryTokenInput().Match(form.Groups["body"].Value);

        return new RenumberForm(
            action.Success ? WebUtility.HtmlDecode(action.Groups["action"].Value) : RenumberUri,
            antiforgeryToken.Success ? antiforgeryToken.Groups["token"].Value : null,
            NumberInput().Match(form.Groups["body"].Value).Groups["number"].Value);
    }

    private WebApplicationFactory<Program> CreateHost(StubTranslationSystem translationSystem) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            // Registered after the app's own setup, so these win. Nothing goes to the network.
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = new UnreachableServer());
            services.AddHttpClient(TranslationSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => translationSystem);
            services.AddHttpClient(AuthSystemClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new UnreachableServer());
        }));

    private static HttpRequestMessage RenumberPost(string pathAndQuery, string antiforgeryToken, string number) =>
        FormPost(
            pathAndQuery,
            RenumberFormName,
            antiforgeryToken,
            new Dictionary<string, string> { ["RenumberInput.Version"] = number });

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

    private sealed record RenumberForm(string Action, string? AntiforgeryToken, string Number);

    /// <summary>
    /// An admin's list with one version to correct (50) and one with no renumber link (48.7), as if its row
    /// were read by somebody who may not correct it.
    /// </summary>
    private sealed class StubTranslationSystem : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> _sentNumbers = new();
        private string _storedNumber = "50";
        private bool _rowIsGone;
        private int _writes;

        public (HttpStatusCode Status, string ErrorCode)? Refusal { get; init; }

        public bool LosesTheAnswerAfterSaving { get; init; }

        public bool RowGoesAwayOnTheWrite { get; init; }

        public bool OffersRegister { get; init; } = true;

        /// <summary>How many requests other than a read reached the API.</summary>
        public int Writes => _writes;

        public IReadOnlyList<string> SentNumbers => [.. _sentNumbers];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");
            if (request.Method != HttpMethod.Get)
            {
                Interlocked.Increment(ref _writes);
            }

            if (uri.GetLeftPart(UriPartial.Path) == $"{TmsOrigin}/")
            {
                return StubAnswers.HateoasJson(new DiscoveryResponse("tms")
                {
                    Links =
                    [
                        new LinkDto(GameVersionsHref.AbsoluteUri, Rels.GameVersions, "GET"),
                        new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                    ]
                });
            }

            if (uri == GameVersionsHref && request.Method == HttpMethod.Get)
            {
                return LoadGameVersions();
            }

            if (uri == GameVersionsHref && request.Method == HttpMethod.Post)
            {
                return await RegisterAsync(request, cancellationToken);
            }

            if (uri == RenumberHref && request.Method == HttpMethod.Put)
            {
                return await RenumberAsync(request, cancellationToken);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private HttpResponseMessage LoadGameVersions()
        {
            List<GameVersionResponse> items = [];
            if (!_rowIsGone)
            {
                items.Add(MistypedVersion());
            }

            items.Add(new GameVersionResponse(
                GameVersionId.Create(Guid.Parse(OtherVersionId)),
                "48.7",
                DateTimeOffset.UnixEpoch,
                GameVersionStatus.Processed));

            return StubAnswers.HateoasJson(new CollectionResponse<GameVersionResponse>
            {
                Items = items,
                Links = OffersRegister ? [new LinkDto(GameVersionsHref.AbsoluteUri, Rels.Register, "POST")] : []
            });
        }

        private async Task<HttpResponseMessage> RenumberAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Read as text, because the website repeats a request with no answer and sends the same content.
            string body = await request.Content.ShouldNotBeNull().ReadAsStringAsync(cancellationToken);
            RenumberGameVersionRequest renumber =
                JsonSerializer.Deserialize<RenumberGameVersionRequest>(body, JsonSerializerOptions.Web)
                ?? throw new InvalidOperationException("A correction with no body.");
            _sentNumbers.Enqueue(renumber.Version);
            _rowIsGone = RowGoesAwayOnTheWrite;

            if (Refusal is { } refusal)
            {
                return new HttpResponseMessage(refusal.Status)
                {
                    Content = JsonContent.Create(new
                    {
                        title = "Refused",
                        status = (int)refusal.Status,
                        errorCode = refusal.ErrorCode
                    })
                };
            }

            _storedNumber = renumber.Version;

            return LosesTheAnswerAfterSaving
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : StubAnswers.HateoasJson(MistypedVersion());
        }

        private static async Task<HttpResponseMessage> RegisterAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RegisterGameVersionRequest register = await request.Content.ShouldNotBeNull()
                .ReadFromJsonAsync<RegisterGameVersionRequest>(cancellationToken)
                ?? throw new InvalidOperationException("A register with no body.");

            return StubAnswers.HateoasJson(new GameVersionResponse(
                GameVersionId.Create(Guid.NewGuid()),
                register.Version,
                DateTimeOffset.UnixEpoch,
                GameVersionStatus.Unprocessed));
        }

        private GameVersionResponse MistypedVersion() =>
            new(GameVersionId.Create(Guid.Parse(MistypedVersionId)), _storedNumber, DateTimeOffset.UnixEpoch, GameVersionStatus.Processed)
            {
                Links = [new LinkDto(RenumberHref.AbsoluteUri, Rels.Renumber, "PUT")]
            };
    }
}

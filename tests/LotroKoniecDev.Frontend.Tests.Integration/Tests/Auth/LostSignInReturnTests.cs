using System.Net;
using System.Net.Http.Json;
using System.Net.Mime;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Auth;

/// <summary>
/// #1578: a return from the sign-in server that the website can no longer match, through the real OIDC
/// handler. The visitor ends on the wanted page, in a new sign-in or on the "took too long" page, and the
/// error page stays for a real failure of the sign-in server.
/// </summary>
public sealed class LostSignInReturnTests : IClassFixture<ProductionFrontendFactory>, IDisposable
{
    private const string ClientId = "lotrokoniecdev-frontend";
    private const string CallbackPath = "/callback";
    private const string ErrorPath = "/Error";
    private const string LoginPath = "/auth/login";
    private const string LoginExpiredPath = "/auth/login-expired";
    private const string LoginExpiredTitle = "<title>Logowanie trwało za długo — lotro-translator.pl</title>";
    private const string WantedPage = "/editor/0b8f7c1e-5d2a-4c3b-9e8f-1a2b3c4d5e6f?saved=true";
    private const string Issuer = "https://auth.staging.invalid";
    private const string AuthorizationEndpoint = $"{Issuer}/connect/authorize";
    private const string CorrelationCookiePrefix = ".AspNetCore.Correlation.";
    private const string NonceCookiePrefix = ".AspNetCore.OpenIdConnect.Nonce.";

    private readonly ProductionFrontendFactory _factory;
    private readonly RSA _signingRsa = RSA.Create(2048);
    private readonly RsaSecurityKey _signingKey;

    [Fact]
    public async Task Get_ReturnWithNoCorrelationCookie_StartsTheSignInAgainForTheSamePage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        SignInStart restart = ReadSignInStart(response);
        restart.State.ShouldNotBe(start.State);
        PropertiesIn(host, restart.State).RedirectUri.ShouldBe(WantedPage);
        CookieJarBrowser.SetCookiesOf(response)
            .ShouldContain(cookie => cookie.StartsWith(CorrelationCookiePrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Get_ReturnOfTheRestartedSignIn_SignsTheVisitorInOnTheSamePage()
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = new(host);
        using HttpResponseMessage lostReturn = await browser.GetAsync(ReturnAddress(start.State));
        SignInStart restart = ReadSignInStart(lostReturn);
        signInServer.IdToken = MintIdToken(restart.Nonce);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(restart.State));

        // Assert
        LocationOf(response).ShouldBe(WantedPage);
        CookieJarBrowser.SetCookiesOf(response)
            .ShouldContain(cookie => cookie.StartsWith($"{SignedInSession.CookieName}=", StringComparison.Ordinal));
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task Get_SecondReturnWithNoCorrelationCookie_ShowsTheLoginExpiredPageForTheSamePage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser firstReturn = new(host);
        using HttpResponseMessage lostReturn = await firstReturn.GetAsync(ReturnAddress(start.State));
        SignInStart restart = ReadSignInStart(lostReturn);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(restart.State));
        using HttpResponseMessage page = await browser.GetAsync(LocationOf(response));

        // Assert
        LocationOf(response).ShouldBe($"{LoginExpiredPath}?returnUrl={Uri.EscapeDataString(WantedPage)}");
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        string markup = await page.Content.ReadAsStringAsync();
        markup.ShouldContain(LoginExpiredTitle);
        markup.ShouldContain($"href=\"{LoginPath}?returnUrl={Uri.EscapeDataString(WantedPage)}\"");
    }

    [Fact]
    public async Task Get_ReturnWithNoCorrelationCookieForASignedInUser_GoesToTheWantedPage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(WantedPage);
    }

    /// <summary>A visitor who comes back the next day sends such a cookie. It does not make them signed in.</summary>
    [Fact]
    public async Task Get_ReturnWithNoCorrelationCookieAndASessionThatRanOut_StartsTheSignInAgainForTheSamePage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = new(host);
        browser.SetCookie(SignedInSession.CookieName, SignedInSession.RunOutTicket(host));

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        PropertiesIn(host, ReadSignInStart(response).State).RedirectUri.ShouldBe(WantedPage);
    }

    [Fact]
    public async Task Get_ReturnWithNoCorrelationCookieAndASessionTheCookieCheckEnds_StartsTheSignInAgainAndDropsTheCookie()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = new(host);
        browser.SetCookie(SignedInSession.CookieName, SignedInSession.TicketWithNoTokens(host));

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        PropertiesIn(host, ReadSignInStart(response).State).RedirectUri.ShouldBe(WantedPage);
        CookieJarBrowser.SetCookiesOf(response)
            .ShouldContain(cookie => cookie.StartsWith($"{SignedInSession.CookieName}=;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Get_SecondReturnOfTheRestartedSignInThatFinished_GoesToTheWantedPage()
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = new(host);
        using HttpResponseMessage lostReturn = await browser.GetAsync(ReturnAddress(start.State));
        SignInStart restart = ReadSignInStart(lostReturn);
        signInServer.IdToken = MintIdToken(restart.Nonce);
        using HttpResponseMessage firstReturn = await browser.GetAsync(ReturnAddress(restart.State));

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(restart.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(WantedPage);
    }

    /// <summary>Scanners send the bare address. A sign-in answer never carries a token in the query.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("?code=the-code")]
    [InlineData("?code=the-code&state=not-a-state")]
    [InlineData("?id_token=a-token&state=not-a-state")]
    public async Task Get_ReturnWithNoReadableState_ShowsTheLoginExpiredPage(string query)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(CallbackPath + query);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe($"{LoginExpiredPath}?returnUrl=%2F");
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("POST")]
    public async Task Send_ARequestThatIsNoSignInAnswerToTheReturnAddress_ShowsTheLoginExpiredPage(string method)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            new HttpRequestMessage(new HttpMethod(method), CallbackPath));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe($"{LoginExpiredPath}?returnUrl=%2F");
    }

    [Fact]
    public async Task Get_ReturnWithNoReadableStateForASignedInUser_GoesToTheHomePage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync($"{CallbackPath}?code=the-code&state=not-a-state");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe("/");
    }

    /// <summary>The nonce cookie can end before the correlation cookie, and the code is good by then.</summary>
    [Fact]
    public async Task Get_ReturnWithNoNonceCookie_StartsTheSignInAgainForTheSamePage()
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        SignInStart start = await StartSignInAsync(host, LoginPath);
        signInServer.IdToken = MintIdToken(start.Nonce);
        using CookieJarBrowser browser = OpenBrowser(host, start.Cookies, CorrelationCookiePrefix);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        PropertiesIn(host, ReadSignInStart(response).State).RedirectUri.ShouldBe(WantedPage);
    }

    [Fact]
    public async Task Get_ReturnWhoseCodeTheSignInServerNoLongerAccepts_StartsTheSignInAgainForTheSamePage()
    {
        // Arrange
        StubSignInServer signInServer = new()
        {
            TokenStatus = HttpStatusCode.BadRequest,
            TokenError = "invalid_grant"
        };
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = OpenBrowser(host, start.Cookies, CorrelationCookiePrefix, NonceCookiePrefix);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        PropertiesIn(host, ReadSignInStart(response).State).RedirectUri.ShouldBe(WantedPage);
    }

    /// <summary>
    /// A sign-up often takes longer than the cookie lives, and its account exists by then, so the new
    /// sign-in must not ask for the sign-up form again.
    /// </summary>
    [Fact]
    public async Task Get_SignUpReturnWithNoCorrelationCookie_StartsTheSignInAgainWithNoPrompt()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, "/auth/register");
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        start.Prompt.ShouldBe("create");
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        SignInStart restart = ReadSignInStart(response);
        restart.Prompt.ShouldBeNull();
        PropertiesIn(host, restart.State).RedirectUri.ShouldBe(WantedPage);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\t/evil.example/")]
    public async Task Get_ReturnWhoseStateNamesAnotherSiteForASignedInUser_GoesToTheHomePage(string redirectUri)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(StateFor(host, redirectUri)));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe("/");
    }

    [Fact]
    public async Task Get_ReturnWhoseStateNamesAnotherSite_StartsTheSignInAgainForTheHomePage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            ReturnAddress(StateFor(host, "https://evil.example/")));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        PropertiesIn(host, ReadSignInStart(response).State).RedirectUri.ShouldBe("/");
    }

    [Theory]
    [InlineData("error=server_error")]
    [InlineData("error=login_required")]
    [InlineData("iss=https%3A%2F%2Fauth.staging.invalid")]
    public async Task Get_ReturnWithAnErrorAnswerOrNoCode_ShowsTheErrorPage(string answer)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = OpenBrowser(host, start.Cookies, CorrelationCookiePrefix, NonceCookiePrefix);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            $"{CallbackPath}?{answer}&state={Uri.EscapeDataString(start.State)}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(ErrorPath);
    }

    /// <summary>A failure of the sign-in server is not a lost sign-in, so a live session does not hide it.</summary>
    [Fact]
    public async Task Get_ReturnWithAnErrorAnswerForASignedInUser_ShowsTheErrorPage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = OpenBrowser(host, start.Cookies, CorrelationCookiePrefix, NonceCookiePrefix);
        browser.SetCookie(SignedInSession.CookieName, SignedInSession.ProtectedTicket(host));

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            $"{CallbackPath}?error=server_error&state={Uri.EscapeDataString(start.State)}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(ErrorPath);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "server_error", HttpStatusCode.OK, MediaTypeNames.Application.Json)]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request", HttpStatusCode.OK, MediaTypeNames.Application.Json)]
    [InlineData(HttpStatusCode.OK, null, HttpStatusCode.InternalServerError, MediaTypeNames.Application.Json)]
    [InlineData(HttpStatusCode.OK, null, HttpStatusCode.OK, MediaTypeNames.Text.Plain)]
    public async Task Get_ReturnWhileTheSignInServerFailsACall_ShowsTheErrorPage(
        HttpStatusCode tokenStatus,
        string? tokenError,
        HttpStatusCode userInfoStatus,
        string userInfoContentType)
    {
        // Arrange
        StubSignInServer signInServer = new()
        {
            TokenStatus = tokenStatus,
            TokenError = tokenError,
            UserInfoStatus = userInfoStatus,
            UserInfoContentType = userInfoContentType
        };
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        SignInStart start = await StartSignInAsync(host, LoginPath);
        signInServer.IdToken = MintIdToken(start.Nonce);
        using CookieJarBrowser browser = OpenBrowser(host, start.Cookies, CorrelationCookiePrefix, NonceCookiePrefix);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(ErrorPath);
    }

    /// <summary>The restart mark only stops a second restart. It does not hide a real failure.</summary>
    [Fact]
    public async Task Get_ReturnOfTheRestartedSignInWithAnErrorAnswer_ShowsTheErrorPage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = new(host);
        using HttpResponseMessage lostReturn = await browser.GetAsync(ReturnAddress(start.State));
        SignInStart restart = ReadSignInStart(lostReturn);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            $"{CallbackPath}?error=server_error&state={Uri.EscapeDataString(restart.State)}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(ErrorPath);
    }

    [Fact]
    public async Task Get_ReturnWithAnIdTokenSignedWithAnotherKey_ShowsTheErrorPage()
    {
        // Arrange
        using RSA otherRsa = RSA.Create(2048);
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        SignInStart start = await StartSignInAsync(host, LoginPath);
        signInServer.IdToken = MintIdToken(start.Nonce, new RsaSecurityKey(otherRsa) { KeyId = _signingKey.KeyId });
        using CookieJarBrowser browser = OpenBrowser(host, start.Cookies, CorrelationCookiePrefix, NonceCookiePrefix);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(ErrorPath);
    }

    [Fact]
    public async Task Get_ReturnWhoseTokenAnswerHasNoIdToken_ShowsTheErrorPage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = OpenBrowser(host, start.Cookies, CorrelationCookiePrefix, NonceCookiePrefix);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(start.State));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(ErrorPath);
    }

    /// <summary>ASP.NET Core reads at most 1,024 form fields, so this form cannot be read.</summary>
    [Fact]
    public async Task Post_AFormTheWebsiteCannotReadToTheReturnAddress_ShowsTheErrorPage()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = new(host);
        HttpRequestMessage request = new(HttpMethod.Post, CallbackPath)
        {
            Content = new FormUrlEncodedContent(
                Enumerable.Range(0, 1100).Select(index => KeyValuePair.Create($"field{index}", "value")))
        };

        // Act
        using HttpResponseMessage response = await browser.SendAsync(request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(ErrorPath);
    }

    /// <summary>
    /// Loki is the only place that shows what the visitor saw. One line covers a stale tab and a replayed
    /// address, so it is a Warning (#977).
    /// </summary>
    [Theory]
    [InlineData("?code=the-code&state={state}", true, false, "WantedPage")]
    [InlineData("?code=the-code&state={state}", false, false, "Restarted")]
    [InlineData("?code=the-code", false, false, "LoginExpiredPage")]
    [InlineData("?error=server_error&state={state}", false, true, "ErrorPage")]
    public async Task Get_ReturnTheWebsiteCannotFinish_LogsWhatTheVisitorGot(
        string query,
        bool isSignedIn,
        bool hasTheSignInCookies,
        string expectedOutcome)
    {
        // Arrange
        CapturingLoggerFactory log = new();
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer(), log);
        SignInStart start = await StartSignInAsync(host, LoginPath);
        using CookieJarBrowser browser = hasTheSignInCookies
            ? OpenBrowser(host, start.Cookies, CorrelationCookiePrefix, NonceCookiePrefix)
            : new CookieJarBrowser(host);
        if (isSignedIn)
        {
            browser.SetCookie(SignedInSession.CookieName, SignedInSession.ProtectedTicket(host));
        }

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            CallbackPath + query.Replace("{state}", Uri.EscapeDataString(start.State), StringComparison.Ordinal));

        // Assert
        CapturingLoggerFactory.LogEntry entry = RemoteFailureLinesOf(log).ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldEndWith($"Visitor outcome: {expectedOutcome}");
        entry.Exception.ShouldNotBeNull();
    }

    /// <summary>The second host cannot load the discovery document, so the "took too long" page would be wrong.</summary>
    [Fact]
    public async Task Get_SecondReturnWithNoCorrelationCookieWhileTheSignInServerIsDown_ShowsTheLoginUnavailablePage()
    {
        // Arrange
        using WebApplicationFactory<Program> firstHost = CreateHost(new StubSignInServer());
        SignInStart start = await StartSignInAsync(firstHost, LoginPath);
        using CookieJarBrowser firstReturn = new(firstHost);
        using HttpResponseMessage lostReturn = await firstReturn.GetAsync(ReturnAddress(start.State));
        SignInStart restart = ReadSignInStart(lostReturn);
        using WebApplicationFactory<Program> host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = new UnreachableServer())));
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(restart.State));
        using HttpResponseMessage page = await browser.GetAsync(LocationOf(response));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe($"{LoginPath}?returnUrl={Uri.EscapeDataString(WantedPage)}");
        page.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Get_ReturnWithNoReadableStateWhileTheSignInServerIsDown_LogsTheLoginUnavailablePage()
    {
        // Arrange
        CapturingLoggerFactory log = new();
        using WebApplicationFactory<Program> host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerFactory>(log);
                services.Configure<OpenIdConnectOptions>(
                    OpenIdConnectDefaults.AuthenticationScheme,
                    options => options.BackchannelHttpHandler = new UnreachableServer());
            }));
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(CallbackPath);

        // Assert
        CapturingLoggerFactory.LogEntry entry = RemoteFailureLinesOf(log).ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldEndWith("Visitor outcome: LoginUnavailable");
    }

    public void Dispose()
    {
        _signingRsa.Dispose();
    }

    public LostSignInReturnTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
        _signingKey = new RsaSecurityKey(_signingRsa) { KeyId = Guid.NewGuid().ToString("N") };
    }

    private WebApplicationFactory<Program> CreateHost(StubSignInServer signInServer, ILoggerFactory? log = null)
    {
        OpenIdConnectConfiguration configuration = new()
        {
            Issuer = Issuer,
            AuthorizationEndpoint = AuthorizationEndpoint,
            TokenEndpoint = StubSignInServer.TokenEndpoint,
            UserInfoEndpoint = StubSignInServer.UserInfoEndpoint
        };
        configuration.SigningKeys.Add(_signingKey);

        // Registered after the app's own setup, so these win. No network call is made.
        return _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            if (log is not null)
            {
                services.AddSingleton(log);
            }

            services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = configuration;
                options.BackchannelHttpHandler = signInServer;
            });
        }));
    }

    /// <summary>Starts in a browser of its own, so the return arrives without the cookies unless a test copies them.</summary>
    private static async Task<SignInStart> StartSignInAsync(WebApplicationFactory<Program> host, string startPath)
    {
        using CookieJarBrowser browser = new(host);
        using HttpResponseMessage challenge = await browser.GetAsync(
            $"{startPath}?returnUrl={Uri.EscapeDataString(WantedPage)}");
        return ReadSignInStart(challenge);
    }

    private static SignInStart ReadSignInStart(HttpResponseMessage response)
    {
        Dictionary<string, StringValues> query = QueryHelpers.ParseQuery(new Uri(LocationOf(response)).Query);

        return new SignInStart(
            query["state"].ToString(),
            query["nonce"].ToString(),
            query.TryGetValue("prompt", out StringValues prompt) ? prompt.ToString() : null,
            CookieJarBrowser.SetCookiesOf(response));
    }

    private static CookieJarBrowser OpenBrowser(
        WebApplicationFactory<Program> host,
        IEnumerable<string> setCookies,
        params string[] keptPrefixes)
    {
        CookieJarBrowser browser = new(host);
        foreach (string[] cookie in setCookies
                     .Where(setCookie => keptPrefixes.Any(prefix => setCookie.StartsWith(prefix, StringComparison.Ordinal)))
                     .Select(setCookie => setCookie.Split(';', 2)[0].Split('=', 2)))
        {
            browser.SetCookie(cookie[0], cookie[1]);
        }

        return browser;
    }

    private static string ReturnAddress(string state) =>
        $"{CallbackPath}?code=the-code&state={Uri.EscapeDataString(state)}";

    private static string LocationOf(HttpResponseMessage response) =>
        response.Headers.Location?.OriginalString
        ?? throw new InvalidOperationException($"The website answered {response.StatusCode} with no redirect.");

    private static AuthenticationProperties PropertiesIn(WebApplicationFactory<Program> host, string state) =>
        OpenIdConnectOptionsOf(host).StateDataFormat.Unprotect(state)
        ?? throw new InvalidOperationException("The website cannot read its own state.");

    private static string StateFor(WebApplicationFactory<Program> host, string redirectUri) =>
        OpenIdConnectOptionsOf(host).StateDataFormat.Protect(new AuthenticationProperties { RedirectUri = redirectUri });

    private static OpenIdConnectOptions OpenIdConnectOptionsOf(WebApplicationFactory<Program> host) =>
        host.Services
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);

    private static IEnumerable<CapturingLoggerFactory.LogEntry> RemoteFailureLinesOf(CapturingLoggerFactory log) =>
        log.Entries.Where(entry => entry.Message.StartsWith("OIDC remote failure:", StringComparison.Ordinal));

    private string MintIdToken(string nonce, RsaSecurityKey? signingKey = null)
    {
        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = Issuer,
            Audience = ClientId,
            Subject = new ClaimsIdentity([new Claim("sub", SignedInSession.Subject), new Claim("nonce", nonce)]),
            IssuedAt = DateTime.UtcNow,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(signingKey ?? _signingKey, SecurityAlgorithms.RsaSha256)
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed record SignInStart(string State, string Nonce, string? Prompt, string[] Cookies);

    /// <summary>With no setting changed, it answers a good sign-in once it has the ID token.</summary>
    private sealed class StubSignInServer : HttpMessageHandler
    {
        public const string TokenEndpoint = $"{Issuer}/connect/token";
        public const string UserInfoEndpoint = $"{Issuer}/connect/userinfo";

        public string? IdToken { get; set; }

        public HttpStatusCode TokenStatus { get; init; } = HttpStatusCode.OK;

        public string? TokenError { get; init; }

        public HttpStatusCode UserInfoStatus { get; init; } = HttpStatusCode.OK;

        public string UserInfoContentType { get; init; } = MediaTypeNames.Application.Json;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HttpResponseMessage response = request.RequestUri?.AbsoluteUri switch
            {
                TokenEndpoint when TokenError is not null => new HttpResponseMessage(TokenStatus)
                {
                    Content = JsonContent.Create(new Dictionary<string, object?> { ["error"] = TokenError })
                },
                TokenEndpoint => new HttpResponseMessage(TokenStatus)
                {
                    Content = JsonContent.Create(new Dictionary<string, object?>
                    {
                        ["access_token"] = "first-access-token",
                        ["token_type"] = "Bearer",
                        ["expires_in"] = 300,
                        ["refresh_token"] = "first-refresh-token",
                        ["id_token"] = IdToken
                    })
                },
                UserInfoEndpoint => new HttpResponseMessage(UserInfoStatus)
                {
                    Content = new StringContent(
                        $$"""{"sub":"{{SignedInSession.Subject}}"}""",
                        Encoding.UTF8,
                        UserInfoContentType)
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };

            return Task.FromResult(response);
        }
    }
}

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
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
/// #1099 (ADR-0087): a returning user whose website session ended is signed in with no click, through the
/// real OIDC handler. The cookie <see cref="RememberedCookieName"/> says that this browser is worth asking
/// for. A page that needs a login already goes to the sign-in, but Blazor's script needs the same full page load
/// there (#1955).
/// </summary>
public sealed class SilentSignInTests : IClassFixture<ProductionFrontendFactory>, IDisposable
{
    private const string RememberedCookieName = ".lotrokoniecdev.remembered-sign-in";
    private const string RememberedCookieDeleted = $"{RememberedCookieName}=; expires=Thu, 01 Jan 1970";
    private const string RememberedClaimType = "remembered_sign_in";
    private const string EnhancedNavigationAccept = "text/html; blazor-enhanced-nav=on";
    private const string SpeculativeLoadHeader = "Sec-Purpose";
    private const string SilentMark = ".silent";
    private const string ClientId = "lotrokoniecdev-frontend";
    private const string CallbackPath = "/callback";
    private const string WantedPage = "/regulamin?from=discord";
    private const string ListWithFilters = "/translations?search=Pasterz%20%C5%82%C4%85k%20%7C%20Shire&page=2";
    private const string SessionExpiredText = "Twoja sesja wygasła. Zaloguj się ponownie, aby kontynuować.";
    private const string Issuer = "https://auth.staging.invalid";
    private const string AuthorizationEndpoint = $"{Issuer}/connect/authorize";

    private readonly ProductionFrontendFactory _factory;
    private readonly RSA _signingRsa = RSA.Create(2048);
    private readonly RsaSecurityKey _signingKey;

    [Theory]
    [InlineData("/")]
    [InlineData("/instalacja")]
    [InlineData("/regulamin?from=discord")]
    [InlineData("/regulamin?from=Pasterz%20%C5%82%C4%85k%20%7C%20Shire&page=2")]
    public async Task Get_PublicPageAsARememberedVisitor_AsksTheSignInServerWithNoScreenForTheSamePage(string page)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(page);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        AuthorizeQueryOf(response)["prompt"].ToString().ShouldBe("none");
        PropertiesIn(host, AuthorizeQueryOf(response)["state"].ToString()).RedirectUri.ShouldBe(page);
    }

    /// <summary>Whatever happens on the way, the next page view must not start the trip again.</summary>
    [Fact]
    public async Task Get_PublicPageAsARememberedVisitor_DeletesTheCookieOnTheWayOut()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(WantedPage);

        // Assert
        RememberedCookieIn(response).ShouldHaveSingleItem().ShouldStartWith(RememberedCookieDeleted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tampered")]
    public async Task Get_PublicPageWithNoRememberedSignIn_ShowsThePage(string? cookieValue)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = new(host);
        if (cookieValue is not null)
        {
            browser.SetCookie(RememberedCookieName, cookieValue);
        }

        // Act
        using HttpResponseMessage response = await browser.GetAsync(WantedPage);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Get_PublicPageAsASignedInUser_ShowsThePageAndKeepsTheCookie()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);
        browser.SetCookie(RememberedCookieName, "1");

        // Act
        using HttpResponseMessage response = await browser.GetAsync(WantedPage);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        RememberedCookieIn(response).ShouldBeEmpty();
    }

    /// <summary>
    /// The last row has no page of its own. The website answers it with the "not found" page, which it runs
    /// at another address.
    /// </summary>
    [Theory]
    [InlineData("/auth/login-expired", HttpStatusCode.OK)]
    [InlineData("/auth/login-unavailable", HttpStatusCode.OK)]
    [InlineData("/auth/access-denied", HttpStatusCode.OK)]
    [InlineData("/Error", HttpStatusCode.OK)]
    [InlineData("/bad-request", HttpStatusCode.OK)]
    [InlineData("/not-found", HttpStatusCode.OK)]
    [InlineData("/no-such-page", HttpStatusCode.NotFound)]
    public async Task Get_APageThatReportsOnASignInOrAnError_ShowsThePageAndKeepsTheCookie(
        string page,
        HttpStatusCode expectedStatus)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(page);

        // Assert
        response.StatusCode.ShouldBe(expectedStatus);
        RememberedCookieIn(response).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/favicon.ico")]
    public async Task Get_AnAddressThatIsNoPage_AnswersItAndKeepsTheCookie(string address)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(address);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        RememberedCookieIn(response).ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_APageThatNeedsALogin_KeepsItsOwnWayToTheSignIn()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync("/dashboard");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldContain("/auth/login?ReturnUrl=%2Fdashboard");
        RememberedCookieIn(response).ShouldBeEmpty();
    }

    /// <summary>
    /// A link clicked in a tab left open. The script's fetch carries no cookie of the sign-in server, so the
    /// answer tells it to load the page in full. The address must be in the header: without it the script
    /// never stops on an address with a "#" in it.
    /// </summary>
    [Fact]
    public async Task Get_PublicPageThroughAScriptAsARememberedVisitor_AsksForAFullPageLoadAndKeepsTheCookie()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            PageRequest(WantedPage, "Accept", EnhancedNavigationAccept));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        response.Headers.GetValues("blazor-enhanced-nav").ShouldBe(["allow"]);
        response.Headers.GetValues("blazor-enhanced-nav-redirect-location").ShouldBe([WantedPage]);
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        RememberedCookieIn(response).ShouldBeEmpty();
    }

    /// <summary>
    /// The framework takes only the exact header for its script. Another caller does not read the address in
    /// the header, so the empty answer would leave it with a blank page.
    /// </summary>
    [Theory]
    [InlineData("text/html; blazor-enhanced-nav=on, text/html")]
    [InlineData("text/html; blazor-enhanced-nav=on; q=0.9")]
    public async Task Get_PublicPageWithAnAcceptHeaderThatIsNotExactlyTheScripts_AsksTheSignInServer(string accept)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(PageRequest(WantedPage, "Accept", accept));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
    }

    /// <summary>
    /// A link clicked, or Back pressed, in a tab whose session ended. The script follows the redirect to the login
    /// route, and its answer sends the browser to that route with a page load.
    /// </summary>
    [Fact]
    public async Task Get_APageThatNeedsALoginThroughAScript_AsksForAFullPageLoadOfTheLoginRoute()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        using HttpResponseMessage redirect = await browser.SendAsync(
            PageRequest(ListWithFilters, "Accept", EnhancedNavigationAccept));
        string loginRoute = new Uri(new Uri("https://localhost"), LocationOf(redirect)).PathAndQuery;

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            PageRequest(loginRoute, "Accept", EnhancedNavigationAccept));

        // Assert
        loginRoute.ShouldStartWith("/auth/login?");
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        response.Headers.GetValues("blazor-enhanced-nav").ShouldBe(["allow"]);
        response.Headers.GetValues("blazor-enhanced-nav-redirect-location").ShouldBe([loginRoute]);
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
        CookieJarBrowser.SetCookiesOf(response).ShouldBeEmpty();
    }

    /// <summary>
    /// The page load the script asked for, and any other caller: only the exact header is the script's.
    /// </summary>
    [Theory]
    [InlineData("text/html,application/xhtml+xml,*/*;q=0.8")]
    [InlineData("text/html; blazor-enhanced-nav=on, text/html")]
    [InlineData("text/html; blazor-enhanced-nav=on; q=0.9")]
    public async Task Get_TheLoginRouteOfAPageWithNoScript_AsksTheSignInServerForThatPage(string accept)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = new(host);
        using HttpResponseMessage redirect = await browser.SendAsync(PageRequest(ListWithFilters, "Accept", accept));

        // Act
        using HttpResponseMessage response = await browser.SendAsync(PageRequest(LocationOf(redirect), "Accept", accept));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        PropertiesIn(host, AuthorizeQueryOf(response)["state"].ToString()).RedirectUri.ShouldBe(ListWithFilters);
    }

    /// <summary>The browser may drop the answer of a page it loads ahead of time.</summary>
    [Theory]
    [InlineData("prefetch")]
    [InlineData("prefetch;prerender")]
    public async Task Get_PublicPageLoadedAheadOfTime_AsksTheSignInServerAndKeepsTheCookie(string purpose)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            PageRequest(WantedPage, SpeculativeLoadHeader, purpose));

        // Assert
        LocationOf(response).ShouldStartWith($"{AuthorizationEndpoint}?");
        RememberedCookieIn(response).ShouldBeEmpty();
    }

    /// <summary>The page itself needs no sign-in, so an outage must not hide it (#1208).</summary>
    [Fact]
    public async Task Get_PublicPageWithNoCopyOfTheDiscoveryDocument_ShowsThePageKeepsTheCookieAndLogsAWarning()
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
        using CookieJarBrowser browser = OpenRememberedBrowser(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(WantedPage);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        RememberedCookieIn(response).ShouldBeEmpty();
        CapturingLoggerFactory.LogEntry entry = log.Entries
            .Where(line => line.Message.Contains("a returning user sees the page signed out", StringComparison.Ordinal))
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Exception.ShouldNotBeNull();
    }

    /// <summary>
    /// The sign-in server forgot the visitor, for example after a password change in another browser. It is
    /// a normal answer, so nobody has to look at the log (#977).
    /// </summary>
    [Fact]
    public async Task Get_ReturnOfASilentSignInTheServerRefused_ShowsTheWantedPageSignedOutWithNoWarning()
    {
        // Arrange
        CapturingLoggerFactory log = new();
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer(), log);
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        string state = await StartSilentSignInAsync(browser);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress("error=login_required", state));
        using HttpResponseMessage page = await browser.GetAsync(LocationOf(response));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(WantedPage);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).ShouldNotContain(SessionExpiredText);
        SignInLinesOf(log).Where(entry => entry.Level >= LogLevel.Warning).ShouldBeEmpty();
        SignInLinesOf(log)
            .Where(entry => entry.Message.StartsWith("The sign-in server no longer knows", StringComparison.Ordinal))
            .ShouldHaveSingleItem()
            .Level.ShouldBe(LogLevel.Information);
    }

    [Theory]
    [InlineData("error=server_error")]
    [InlineData("code=the-code")]
    [InlineData("iss=https%3A%2F%2Fauth.staging.invalid")]
    public async Task Get_ReturnOfASilentSignInThatFailed_ShowsTheWantedPageAndLogsAWarning(string answer)
    {
        // Arrange: the stub gives no ID token, so the code fails too
        CapturingLoggerFactory log = new();
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer(), log);
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        string state = await StartSilentSignInAsync(browser);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(answer, state));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(WantedPage);
        CapturingLoggerFactory.LogEntry entry = log.Entries
            .Where(line => line.Message.StartsWith("OIDC remote failure:", StringComparison.Ordinal))
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldEndWith("Visitor outcome: WantedPageAfterASilentSignIn");
    }

    /// <summary>
    /// An ordinary sign-in in this state starts again by itself, and that one may show the login page.
    /// </summary>
    [Fact]
    public async Task Get_ReturnOfASilentSignInWithNoCorrelationCookie_ShowsTheWantedPageAndStartsNoNewSignIn()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser firstBrowser = OpenRememberedBrowser(host);
        string state = await StartSilentSignInAsync(firstBrowser);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress("code=the-code", state));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(WantedPage);
    }

    /// <summary>
    /// The website restarted during the trip and the sign-in server is down, so the second host has no copy
    /// of the discovery document. The visitor asked for no sign-in, so "login unavailable" would be wrong.
    /// </summary>
    [Theory]
    [InlineData("code=the-code")]
    [InlineData("error=server_error")]
    [InlineData("error=login_required")]
    public async Task Get_FailedReturnOfASilentSignInWhileTheSignInServerIsDown_ShowsTheWantedPage(string answer)
    {
        // Arrange
        using WebApplicationFactory<Program> firstHost = CreateHost(new StubSignInServer());
        using CookieJarBrowser firstBrowser = OpenRememberedBrowser(firstHost);
        using HttpResponseMessage trip = await firstBrowser.GetAsync(WantedPage);
        string state = AuthorizeQueryOf(trip)["state"].ToString();
        using WebApplicationFactory<Program> host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = new UnreachableServer())));
        using CookieJarBrowser browser = new(host);
        foreach (string[] cookie in CookieJarBrowser.SetCookiesOf(trip)
                     .Select(setCookie => setCookie.Split(';', 2)[0].Split('=', 2)))
        {
            browser.SetCookie(cookie[0], cookie[1]);
        }

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(answer, state));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe(WantedPage);
    }

    /// <summary>
    /// The way out kept the cookie here, so the wanted page would start the next trip, and that one the
    /// next.
    /// </summary>
    [Theory]
    [InlineData("error=login_required")]
    [InlineData("error=server_error")]
    public async Task Get_FailedReturnOfAPageLoadedAheadOfTime_DeletesTheCookie(string answer)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        using HttpResponseMessage trip = await browser.SendAsync(
            PageRequest(WantedPage, SpeculativeLoadHeader, "prefetch"));
        string state = AuthorizeQueryOf(trip)["state"].ToString();

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            PageRequest(ReturnAddress(answer, state), SpeculativeLoadHeader, "prefetch"));

        // Assert
        LocationOf(response).ShouldBe(WantedPage);
        RememberedCookieIn(response).ShouldHaveSingleItem().ShouldStartWith(RememberedCookieDeleted);
    }

    /// <summary>The cookie in the browser then belongs to a sign-in another tab has just finished.</summary>
    [Theory]
    [InlineData("error=login_required")]
    [InlineData("error=server_error")]
    public async Task Get_FailedReturnWhileAnotherTabSignedIn_KeepsTheCookie(string answer)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        string state = await StartSilentSignInAsync(browser);
        browser.SetCookie(RememberedCookieName, "1");

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(answer, state));

        // Assert
        LocationOf(response).ShouldBe(WantedPage);
        RememberedCookieIn(response).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("error=login_required")]
    [InlineData("error=server_error")]
    public async Task Get_FailedReturnWhoseStateNamesAnotherSite_GoesToTheHomePage(string answer)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        AuthenticationProperties properties = new() { RedirectUri = "https://evil.example/" };
        properties.Items[SilentMark] = bool.TrueString;
        string state = OpenIdConnectOptionsOf(host).StateDataFormat.Protect(properties);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress(answer, state));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        LocationOf(response).ShouldBe("/");
    }

    /// <summary>
    /// The website session ended seconds ago, so the "session expired" message still waits in the browser
    /// (#1814).
    /// </summary>
    [Fact]
    public async Task Get_ReturnOfASilentSignIn_ShowsTheWantedPageSignedInWithNoExpiredSessionMessage()
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        browser.SetCookie(SignedInSession.CookieName, SignedInSession.TicketWithNoTokens(host));
        using HttpResponseMessage trip = await browser.GetAsync(WantedPage);
        Dictionary<string, StringValues> authorizeQuery = AuthorizeQueryOf(trip);
        signInServer.IdToken = MintIdToken(authorizeQuery["nonce"].ToString(), isRemembered: true);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            ReturnAddress("code=the-code", authorizeQuery["state"].ToString()));
        using HttpResponseMessage page = await browser.GetAsync(LocationOf(response));

        // Assert
        LocationOf(response).ShouldBe(WantedPage);
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        string markup = await page.Content.ReadAsStringAsync();
        markup.ShouldContain("Wyloguj");
        markup.ShouldNotContain(SessionExpiredText);
    }

    /// <summary>
    /// The way out deleted the cookie, so without this write the user is signed in with no click once, and
    /// never again.
    /// </summary>
    [Fact]
    public async Task Get_ReturnOfASilentSignIn_WritesTheCookieAgainForThirtyDays()
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        using HttpResponseMessage trip = await browser.GetAsync(WantedPage);
        Dictionary<string, StringValues> authorizeQuery = AuthorizeQueryOf(trip);
        signInServer.IdToken = MintIdToken(authorizeQuery["nonce"].ToString(), isRemembered: true);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            ReturnAddress("code=the-code", authorizeQuery["state"].ToString()));

        // Assert
        LocationOf(response).ShouldBe(WantedPage);
        string[] cookie = RememberedCookieIn(response).ShouldHaveSingleItem().Split("; ");
        cookie.ShouldContain($"{RememberedCookieName}=1");
        cookie.ShouldContain("max-age=2592000");
    }

    /// <summary>
    /// The sign-in server allows 10 calls a minute per visitor, and tabs opened at once make a trip each. So
    /// a trip must not ask for the claims a second time.
    /// </summary>
    [Fact]
    public async Task Get_ReturnOfASilentSignIn_CallsTheSignInServerOnce()
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        using HttpResponseMessage trip = await browser.GetAsync(WantedPage);
        Dictionary<string, StringValues> authorizeQuery = AuthorizeQueryOf(trip);
        signInServer.IdToken = MintIdToken(authorizeQuery["nonce"].ToString(), isRemembered: true);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(
            ReturnAddress("code=the-code", authorizeQuery["state"].ToString()));

        // Assert
        LocationOf(response).ShouldBe(WantedPage);
        signInServer.CalledAddresses.ShouldBe([StubSignInServer.TokenEndpoint]);
    }

    [Fact]
    public async Task Get_ReturnOfARefusedSilentSignInRightAfterTheSessionEnded_StillSaysTheSessionExpired()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new StubSignInServer());
        using CookieJarBrowser browser = OpenRememberedBrowser(host);
        browser.SetCookie(SignedInSession.CookieName, SignedInSession.TicketWithNoTokens(host));
        string state = await StartSilentSignInAsync(browser);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(ReturnAddress("error=login_required", state));
        using HttpResponseMessage page = await browser.GetAsync(LocationOf(response));

        // Assert
        (await page.Content.ReadAsStringAsync()).ShouldContain(SessionExpiredText);
    }

    [Fact]
    public async Task Get_ReturnOfARememberedSignIn_WritesTheCookieForThirtyDays()
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await SignInAsync(browser, signInServer, isRemembered: true);

        // Assert
        RememberedCookieIn(response).ShouldHaveSingleItem().Split("; ").ShouldBe(
            [$"{RememberedCookieName}=1", "max-age=2592000", "path=/", "secure", "samesite=lax", "httponly"],
            ignoreOrder: true);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Get_ReturnOfASignInThatIsNotRemembered_WritesNoCookieAndDeletesAnOldOne(
        bool hasAnOldCookie,
        int expectedDeletes)
    {
        // Arrange
        StubSignInServer signInServer = new();
        using WebApplicationFactory<Program> host = CreateHost(signInServer);
        using CookieJarBrowser browser = hasAnOldCookie ? OpenRememberedBrowser(host) : new CookieJarBrowser(host);

        // Act
        using HttpResponseMessage response = await SignInAsync(browser, signInServer, isRemembered: false);

        // Assert
        LocationOf(response).ShouldBe(WantedPage);
        string[] cookies = RememberedCookieIn(response);
        cookies.Length.ShouldBe(expectedDeletes);
        cookies.ShouldAllBe(cookie => cookie.StartsWith(RememberedCookieDeleted, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        _signingRsa.Dispose();
    }

    public SilentSignInTests(ProductionFrontendFactory factory)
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
            // The real document names it too. Without it a userinfo call would never show in these tests.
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

    private static CookieJarBrowser OpenRememberedBrowser(WebApplicationFactory<Program> host)
    {
        CookieJarBrowser browser = new(host);
        browser.SetCookie(RememberedCookieName, "1");
        return browser;
    }

    private static HttpRequestMessage PageRequest(string pathAndQuery, string headerName, string headerValue)
    {
        HttpRequestMessage request = new(HttpMethod.Get, pathAndQuery);
        request.Headers.TryAddWithoutValidation(headerName, headerValue);
        return request;
    }

    /// <summary>Returns the <c>state</c> the sign-in server sends back.</summary>
    private static async Task<string> StartSilentSignInAsync(CookieJarBrowser browser)
    {
        using HttpResponseMessage response = await browser.GetAsync(WantedPage);
        return AuthorizeQueryOf(response)["state"].ToString();
    }

    /// <summary>A sign-in the user asked for, up to the website's answer to the return.</summary>
    private async Task<HttpResponseMessage> SignInAsync(
        CookieJarBrowser browser,
        StubSignInServer signInServer,
        bool isRemembered)
    {
        using HttpResponseMessage challenge = await browser.GetAsync(
            $"/auth/login?returnUrl={Uri.EscapeDataString(WantedPage)}");
        Dictionary<string, StringValues> query = AuthorizeQueryOf(challenge);
        signInServer.IdToken = MintIdToken(query["nonce"].ToString(), isRemembered);
        return await browser.GetAsync(ReturnAddress("code=the-code", query["state"].ToString()));
    }

    private static string ReturnAddress(string answer, string state) =>
        $"{CallbackPath}?{answer}&state={Uri.EscapeDataString(state)}";

    private static string LocationOf(HttpResponseMessage response) =>
        response.Headers.Location?.OriginalString
        ?? throw new InvalidOperationException($"The website answered {response.StatusCode} with no redirect.");

    private static Dictionary<string, StringValues> AuthorizeQueryOf(HttpResponseMessage response) =>
        QueryHelpers.ParseQuery(new Uri(LocationOf(response)).Query);

    private static string[] RememberedCookieIn(HttpResponseMessage response) =>
        [.. CookieJarBrowser.SetCookiesOf(response)
            .Where(setCookie => setCookie.StartsWith($"{RememberedCookieName}=", StringComparison.Ordinal))];

    private static AuthenticationProperties PropertiesIn(WebApplicationFactory<Program> host, string state) =>
        OpenIdConnectOptionsOf(host).StateDataFormat.Unprotect(state)
        ?? throw new InvalidOperationException("The website cannot read its own state.");

    private static OpenIdConnectOptions OpenIdConnectOptionsOf(WebApplicationFactory<Program> host) =>
        host.Services
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);

    /// <summary>The website's own lines about signing in, and the OIDC handler's.</summary>
    private static IEnumerable<CapturingLoggerFactory.LogEntry> SignInLinesOf(CapturingLoggerFactory log) =>
        log.Entries.Where(entry =>
            entry.Category.StartsWith("LotroKoniecDev.Frontend.Infrastructure.Auth", StringComparison.Ordinal)
            || entry.Category.StartsWith("Microsoft.AspNetCore.Authentication", StringComparison.Ordinal));

    private string MintIdToken(string nonce, bool isRemembered)
    {
        List<Claim> claims = [new Claim("sub", SignedInSession.Subject), new Claim("nonce", nonce)];
        if (isRemembered)
        {
            claims.Add(new Claim(RememberedClaimType, "true", ClaimValueTypes.Boolean));
        }

        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = Issuer,
            Audience = ClientId,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = DateTime.UtcNow,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.RsaSha256)
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    /// <summary>It answers a good sign-in once it has the ID token.</summary>
    private sealed class StubSignInServer : HttpMessageHandler
    {
        public const string TokenEndpoint = $"{Issuer}/connect/token";
        public const string UserInfoEndpoint = $"{Issuer}/connect/userinfo";

        private readonly ConcurrentQueue<string> _calledAddresses = new();

        public IReadOnlyCollection<string> CalledAddresses => _calledAddresses;

        public string? IdToken { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            _calledAddresses.Enqueue(request.RequestUri?.AbsoluteUri ?? string.Empty);
            HttpResponseMessage response = request.RequestUri?.AbsoluteUri switch
            {
                TokenEndpoint => new HttpResponseMessage(HttpStatusCode.OK)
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
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };

            return Task.FromResult(response);
        }
    }
}

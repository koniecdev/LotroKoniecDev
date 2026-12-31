using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Web;
using LotroKoniecDev.Frontend.Infrastructure.Auth;
using LotroKoniecDev.Frontend.Infrastructure.Auth.DeadSession;
using LotroKoniecDev.Frontend.Infrastructure.Auth.SignOut;
using LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;
using LotroKoniecDev.Frontend.Infrastructure.Auth.TokenRefresh;
using LotroKoniecDev.Frontend.Settings;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Auth;

/// <summary>
/// Calls the route handlers directly, with no web host. Login and sign-up answer 503 when the discovery
/// fetch fails, so the "login unavailable" page shows instead of a raw 500 (#311). Both sign-outs revoke the refresh
/// token themselves and never let that revoke stop the sign-out (#964).
/// </summary>
public sealed class AuthEndpointsExtensionsTests
{
    private const string Authority = "https://auth.lotro.test";
    private const string RevocationEndpoint = "https://auth.lotro.test/connect/revoke";
    private const string EndSessionEndpoint = "https://auth.lotro.test/connect/logout";
    private const string RefreshToken = "the-refresh-token";
    private const string IdToken = "the-id-token";

    /// <summary>A real-time guard, so a broken time limit fails the test instead of hanging the run.</summary>
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    public static TheoryData<Exception> AuthorityUnreachableFailures() => new()
    {
        new InvalidOperationException("IDX20803: Unable to obtain configuration from the authority."),
        new HttpRequestException("Connection refused."),
        new TaskCanceledException("The discovery request timed out."),
    };

    [Theory]
    [MemberData(nameof(AuthorityUnreachableFailures))]
    public async Task LoginAsync_WhenDiscoveryFetchFails_ReturnsServiceUnavailableInsteadOfRaw500(
        Exception discoveryFailure)
    {
        IConfigurationManager<OpenIdConnectConfiguration> configurationManager =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        configurationManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OpenIdConnectConfiguration>(discoveryFailure));

        IResult result = await AuthEndpointsExtensions.LoginAsync(
            new DefaultHttpContext(),
            "/dashboard",
            CreateSignInAvailability(configurationManager));

        StatusCodeHttpResult statusResult = result.ShouldBeOfType<StatusCodeHttpResult>();
        statusResult.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task LoginAsync_WhenAuthorityReachable_ReturnsTheOidcChallenge()
    {
        IResult result = await AuthEndpointsExtensions.LoginAsync(
            new DefaultHttpContext(),
            "/dashboard",
            CreateSignInAvailability(CreateReachableConfigurationManager()));

        ChallengeHttpResult challenge = result.ShouldBeOfType<ChallengeHttpResult>();
        challenge.AuthenticationSchemes.ShouldHaveSingleItem()
            .ShouldBe(OpenIdConnectDefaults.AuthenticationScheme);
    }

    [Theory]
    [InlineData("/dashboard", "/dashboard")]
    [InlineData("/translations?status=NeedsReview", "/translations?status=NeedsReview")]
    [InlineData("https://evil.example.com/harvest", "/")]
    [InlineData("//evil.example.com", "/")]
    [InlineData("/\\evil.example.com", "/")]
    // Browsers strip tab and newline, so this would become "//evil.example.com".
    [InlineData("/\t/evil.example.com", "/")]
    [InlineData("/\r\n/evil.example.com", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    public async Task LoginAsync_WhenAuthorityReachable_SanitizesReturnUrlToALocalRedirect(
        string? returnUrl, string expectedRedirectUri)
    {
        IResult result = await AuthEndpointsExtensions.LoginAsync(
            new DefaultHttpContext(),
            returnUrl,
            CreateSignInAvailability(CreateReachableConfigurationManager()));

        ChallengeHttpResult challenge = result.ShouldBeOfType<ChallengeHttpResult>();
        challenge.Properties.ShouldNotBeNull();
        challenge.Properties!.RedirectUri.ShouldBe(expectedRedirectUri);
    }

    [Fact]
    public async Task LoginAsync_WhenNoConfigurationManager_StillReturnsTheOidcChallenge()
    {
        // A missing manager must never turn a login into a false 503.
        IResult result = await AuthEndpointsExtensions.LoginAsync(
            new DefaultHttpContext(),
            "/dashboard",
            CreateSignInAvailability(configurationManager: null));

        result.ShouldBeOfType<ChallengeHttpResult>();
    }

    [Fact]
    public async Task LoginAsync_WhenAuthorityReachable_AsksForNoPrompt()
    {
        IResult result = await AuthEndpointsExtensions.LoginAsync(
            new DefaultHttpContext(),
            "/dashboard",
            CreateSignInAvailability(CreateReachableConfigurationManager()));

        ChallengeHttpResult challenge = result.ShouldBeOfType<ChallengeHttpResult>();
        challenge.Properties.ShouldNotBeNull().GetParameter<string>(OpenIdConnectParameterNames.Prompt).ShouldBeNull();
    }

    /// <summary>
    /// Blazor's script cannot go through the sign-in server, so it is asked to load this same address in full, also
    /// while the sign-in server is down: the full load then shows the "login unavailable" page (#1955).
    /// </summary>
    [Theory]
    [InlineData("?returnUrl=%2Ftranslations%3Fsearch%3D%C5%82uk%26page%3D2")]
    [InlineData("?returnUrl=https%3A%2F%2Fevil.example.com%2Fharvest")]
    [InlineData("")]
    public async Task LoginAsync_ForAFetchOfBlazorsScript_AsksForAFullLoadOfItsOwnAddress(string query)
    {
        HttpContext context = CreateScriptRequest(AuthenticationDependencyInjectionExtensions.LoginPath, query);

        IResult result = await AuthEndpointsExtensions.LoginAsync(
            context,
            "/dashboard",
            CreateSignInAvailability(FailingDiscovery(new HttpRequestException("Connection refused."))));

        result.ShouldBeOfType<EmptyHttpResult>();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
        context.Response.Headers["blazor-enhanced-nav"].ToString().ShouldBe("allow");
        context.Response.Headers["blazor-enhanced-nav-redirect-location"].ToString().ShouldBe($"/auth/login{query}");
        context.Response.Headers.CacheControl.ToString().ShouldBe("no-store");
    }

    [Fact]
    public async Task RegisterAsync_ForAFetchOfBlazorsScript_AsksForAFullLoadOfItsOwnAddress()
    {
        HttpContext context = CreateScriptRequest(
            AuthenticationDependencyInjectionExtensions.RegisterPath, "?returnUrl=%2Fdashboard");

        IResult result = await AuthEndpointsExtensions.RegisterAsync(
            context,
            "/dashboard",
            CreateSignInAvailability(CreateReachableConfigurationManager()));

        result.ShouldBeOfType<EmptyHttpResult>();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
        context.Response.Headers["blazor-enhanced-nav-redirect-location"].ToString()
            .ShouldBe("/auth/register?returnUrl=%2Fdashboard");
    }

    [Theory]
    [MemberData(nameof(AuthorityUnreachableFailures))]
    public async Task RegisterAsync_WhenDiscoveryFetchFails_ReturnsServiceUnavailableInsteadOfRaw500(
        Exception discoveryFailure)
    {
        IConfigurationManager<OpenIdConnectConfiguration> configurationManager =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        configurationManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OpenIdConnectConfiguration>(discoveryFailure));

        IResult result = await AuthEndpointsExtensions.RegisterAsync(
            new DefaultHttpContext(),
            "/dashboard",
            CreateSignInAvailability(configurationManager));

        StatusCodeHttpResult statusResult = result.ShouldBeOfType<StatusCodeHttpResult>();
        statusResult.StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task RegisterAsync_WhenAuthorityReachable_ReturnsTheOidcChallengeWithPromptCreate()
    {
        IResult result = await AuthEndpointsExtensions.RegisterAsync(
            new DefaultHttpContext(),
            "/dashboard",
            CreateSignInAvailability(CreateReachableConfigurationManager()));

        ChallengeHttpResult challenge = result.ShouldBeOfType<ChallengeHttpResult>();
        challenge.AuthenticationSchemes.ShouldHaveSingleItem()
            .ShouldBe(OpenIdConnectDefaults.AuthenticationScheme);
        challenge.Properties.ShouldNotBeNull().GetParameter<string>(OpenIdConnectParameterNames.Prompt)
            .ShouldBe("create");
    }

    [Theory]
    [InlineData("/dashboard", "/dashboard")]
    [InlineData("https://evil.example.com/harvest", "/")]
    [InlineData("//evil.example.com", "/")]
    [InlineData("/\t/evil.example.com", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    public async Task RegisterAsync_WhenAuthorityReachable_SanitizesReturnUrlToALocalRedirect(
        string? returnUrl, string expectedRedirectUri)
    {
        IResult result = await AuthEndpointsExtensions.RegisterAsync(
            new DefaultHttpContext(),
            returnUrl,
            CreateSignInAvailability(CreateReachableConfigurationManager()));

        ChallengeHttpResult challenge = result.ShouldBeOfType<ChallengeHttpResult>();
        challenge.Properties.ShouldNotBeNull().RedirectUri.ShouldBe(expectedRedirectUri);
    }

    [Fact]
    public async Task RegisterAsync_WhenNoConfigurationManager_StillReturnsTheOidcChallenge()
    {
        IResult result = await AuthEndpointsExtensions.RegisterAsync(
            new DefaultHttpContext(),
            "/dashboard",
            CreateSignInAvailability(configurationManager: null));

        result.ShouldBeOfType<ChallengeHttpResult>();
    }

    /// <summary>
    /// A browser that left is not an outage. The real manager fetches without the caller's token, so the
    /// fetch never ends here; the time limit turns a hang into a failed test.
    /// </summary>
    [Fact]
    public async Task LoginAsync_WhenTheBrowserHasLeftAndTheDiscoveryFetchNeverEnds_LetsTheAbortGoUp()
    {
        using CancellationTokenSource browserLeft = new();
        await browserLeft.CancelAsync();
        IConfigurationManager<OpenIdConnectConfiguration> configurationManager =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        configurationManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource<OpenIdConnectConfiguration>().Task);

        await Should.ThrowAsync<OperationCanceledException>(() => AuthEndpointsExtensions.LoginAsync(
                new DefaultHttpContext { RequestAborted = browserLeft.Token },
                "/dashboard",
                CreateSignInAvailability(configurationManager))
            .WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>
    /// The manager ignores the caller's token, so a fetch can still fail on its own after the browser left.
    /// </summary>
    [Fact]
    public async Task LoginAsync_WhenTheDiscoveryFetchFailsAfterTheBrowserLeft_ReturnsServiceUnavailable()
    {
        using CancellationTokenSource browserLeft = new();
        await browserLeft.CancelAsync();
        IConfigurationManager<OpenIdConnectConfiguration> configurationManager =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        configurationManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OpenIdConnectConfiguration>(
                new InvalidOperationException("IDX20803: Unable to obtain configuration from the authority.")));

        IResult result = await AuthEndpointsExtensions.LoginAsync(
            new DefaultHttpContext { RequestAborted = browserLeft.Token },
            "/dashboard",
            CreateSignInAvailability(configurationManager));

        result.ShouldBeOfType<StatusCodeHttpResult>().StatusCode.ShouldBe(StatusCodes.Status503ServiceUnavailable);
    }

    [Fact]
    public async Task LocalSignOutAsync_SignsOutTheCookieAndRedirectsToTheLocalReturnUrl()
    {
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        HttpContext context = CreateSignedInContext(authenticationService, RefreshToken);

        IResult result = await AuthEndpointsExtensions.LocalSignOutAsync(
            context,
            "/account/deletion-scheduled?until=2026-07-25T10%3A00%3A00Z",
            CreateRevoker(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty)));

        RedirectHttpResult redirect = result.ShouldBeOfType<RedirectHttpResult>();
        redirect.Url.ShouldBe("/account/deletion-scheduled?until=2026-07-25T10%3A00%3A00Z");
        // The cookie sign-out is not in the return value, so .Received() is the only proof.
        await authenticationService.Received(1).SignOutAsync(
            context,
            CookieAuthenticationDefaults.AuthenticationScheme,
            Arg.Any<AuthenticationProperties?>());
    }

    /// <summary>Otherwise the next page view would sign the user in again (ADR-0087).</summary>
    [Fact]
    public async Task LocalSignOutAsync_WhenTheBrowserIsRemembered_ForgetsIt()
    {
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);
        context.Request.Headers.Cookie = $"{RememberedSignInCookie.Name}=1";

        await AuthEndpointsExtensions.LocalSignOutAsync(
            context,
            "/account/deletion-scheduled",
            CreateRevoker(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty)));

        context.Response.Headers.SetCookie.ToString()
            .ShouldStartWith($"{RememberedSignInCookie.Name}=; expires=Thu, 01 Jan 1970");
    }

    [Theory]
    [InlineData("no cookie")]
    [InlineData("expired or unreadable cookie")]
    public async Task LocalSignOutAsync_WhenThereIsNoSessionAndTheBrowserIsRemembered_ForgetsTheBrowser(string session)
    {
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        authenticationService.AuthenticateAsync(Arg.Any<HttpContext>(), Arg.Any<string?>())
            .Returns(session == "no cookie" ? AuthenticateResult.NoResult() : AuthenticateResult.Fail("No principal."));
        HttpContext context = CreateContextWith(authenticationService);
        context.Request.Headers.Cookie = $"{RememberedSignInCookie.Name}=1";

        await AuthEndpointsExtensions.LocalSignOutAsync(
            context,
            "/account/deletion-scheduled",
            CreateRevoker(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty)));

        context.Response.Headers.SetCookie.ToString()
            .ShouldStartWith($"{RememberedSignInCookie.Name}=; expires=Thu, 01 Jan 1970");
    }

    [Theory]
    [InlineData("https://evil.example.com/harvest")]
    [InlineData("//evil.example.com")]
    [InlineData("/\\evil.example.com")]
    [InlineData("/\t/evil.example.com")]
    [InlineData("/\r\n/evil.example.com")]
    [InlineData("")]
    [InlineData(null)]
    public async Task LocalSignOutAsync_WhenReturnUrlIsNotLocal_RedirectsHome(string? returnUrl)
    {
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        IResult result = await AuthEndpointsExtensions.LocalSignOutAsync(
            context, returnUrl, CreateRevoker(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty)));

        RedirectHttpResult redirect = result.ShouldBeOfType<RedirectHttpResult>();
        redirect.Url.ShouldBe("/");
    }

    /// <summary>
    /// #1027: the auth server's own revoke at deletion is best effort.
    /// </summary>
    [Fact]
    public async Task LocalSignOutAsync_WhenTheCookieHoldsARefreshToken_RevokesItAtTheDiscoveredEndpoint()
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        await AuthEndpointsExtensions.LocalSignOutAsync(context, "/account/deletion-scheduled", CreateRevoker(authApi));

        authApi.LastRequest.ShouldNotBeNull().RequestUri.ShouldBe(new Uri(RevocationEndpoint));
        authApi.LastRequestBody.ShouldNotBeNull().ShouldContain($"token={RefreshToken}");
    }

    [Theory]
    [InlineData("no cookie")]
    [InlineData("expired or unreadable cookie")]
    public async Task LocalSignOutAsync_WhenThereIsNoSession_RevokesNothingAndStillRedirects(string session)
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        authenticationService.AuthenticateAsync(Arg.Any<HttpContext>(), Arg.Any<string?>())
            .Returns(session == "no cookie" ? AuthenticateResult.NoResult() : AuthenticateResult.Fail("No principal."));
        HttpContext context = CreateContextWith(authenticationService);

        IResult result = await AuthEndpointsExtensions.LocalSignOutAsync(
            context, "/account/deletion-scheduled", CreateRevoker(authApi));

        authApi.LastRequest.ShouldBeNull();
        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/account/deletion-scheduled");
    }

    /// <summary>
    /// Through the real cookie handler: its check skips this request, so no refresh redeems the stored
    /// token before the sign-out revokes it (#1027).
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LocalSignOutAsync_ThroughTheRealCookieCheckWhenDroppedOrNearExpiry_RevokesOnlyTheStoredRefreshToken(
        bool browserDroppedTheRequest,
        bool accessTokenNearItsEnd)
    {
        RecordingAuthApi authApi = new();
        await using ServiceProvider provider = BuildRealAuthentication(authApi);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        HttpContext context = CreateSignOutRequest(
            scope.ServiceProvider,
            accessTokenExpiresAt: accessTokenNearItsEnd
                ? DateTimeOffset.UtcNow.AddSeconds(30)
                : DateTimeOffset.UtcNow.AddMinutes(4),
            path: AuthenticationDependencyInjectionExtensions.LocalSignOutPath);
        if (browserDroppedTheRequest)
        {
            context.RequestAborted = new CancellationToken(canceled: true);
        }

        await AuthEndpointsExtensions.LocalSignOutAsync(
            context,
            "/account/deletion-scheduled",
            scope.ServiceProvider.GetRequiredService<RefreshTokenRevoker>());

        authApi.Requests.ShouldHaveSingleItem().ShouldBe($"{RevocationEndpoint} token={RefreshToken}");
    }

    [Fact]
    public async Task LocalSignOutAsync_WhenTheRevokeFails_StillSignsOutAndRedirects()
    {
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        HttpContext context = CreateSignedInContext(authenticationService, RefreshToken);

        IResult result = await AuthEndpointsExtensions.LocalSignOutAsync(
            context,
            "/account/deletion-scheduled",
            CreateRevoker(StubHttpMessageHandler.Throw(new InvalidOperationException("A new handler failed."))));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/account/deletion-scheduled");
        await authenticationService.Received(1).SignOutAsync(
            context,
            CookieAuthenticationDefaults.AuthenticationScheme,
            Arg.Any<AuthenticationProperties?>());
    }

    [Fact]
    public async Task LogoutAsync_WhenTheCookieHoldsARefreshToken_RevokesItAtTheDiscoveredEndpoint()
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        await AuthEndpointsExtensions.LogoutAsync(context, CreateSignOut(authApi));

        authApi.LastRequest.ShouldNotBeNull().RequestUri.ShouldBe(new Uri(RevocationEndpoint));
        authApi.LastRequestBody.ShouldNotBeNull().ShouldContain($"token={RefreshToken}");
    }

    /// <summary>
    /// The sign-in server is down, so its own cookie stays in the browser. The next page view must not sign
    /// the user in again with it (ADR-0087).
    /// </summary>
    [Fact]
    public async Task LogoutAsync_WhenTheBrowserIsRememberedAndTheDiscoveryDocumentCannotBeRead_ForgetsTheBrowser()
    {
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);
        context.Request.Headers.Cookie = $"{RememberedSignInCookie.Name}=1";

        await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(
                StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
                DiscoveryFrom(FailingDiscovery(new HttpRequestException("Connection refused.")))));

        context.Response.Headers.SetCookie.ToString()
            .ShouldStartWith($"{RememberedSignInCookie.Name}=; expires=Thu, 01 Jan 1970");
    }

    /// <summary>
    /// "Wyloguj" in a tab left open overnight: the website session is gone, but the cookie still says that
    /// the browser is remembered. Without this the next page view would sign the user in again (ADR-0087).
    /// </summary>
    [Theory]
    [InlineData("no cookie")]
    [InlineData("expired or unreadable cookie")]
    public async Task LogoutAsync_WhenThereIsNoSessionAndTheBrowserIsRemembered_ForgetsTheBrowser(string session)
    {
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        authenticationService.AuthenticateAsync(Arg.Any<HttpContext>(), Arg.Any<string?>())
            .Returns(session == "no cookie" ? AuthenticateResult.NoResult() : AuthenticateResult.Fail("No principal."));
        HttpContext context = CreateContextWith(authenticationService);
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("app.lotro.test");
        context.Request.Headers.Cookie = $"{RememberedSignInCookie.Name}=1";

        await AuthEndpointsExtensions.LogoutAsync(
            context, CreateSignOut(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty)));

        context.Response.Headers.SetCookie.ToString()
            .ShouldStartWith($"{RememberedSignInCookie.Name}=; expires=Thu, 01 Jan 1970");
    }

    [Fact]
    public async Task LogoutAsync_WhenSignedIn_SignsOutTheCookieAndRedirectsToTheEndSessionPageWithTheHint()
    {
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        HttpContext context = CreateSignedInContext(authenticationService, RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty)));

        RedirectHttpResult redirect = result.ShouldBeOfType<RedirectHttpResult>();
        redirect.Url.ShouldBe(
            $"{Authority}/connect/logout?post_logout_redirect_uri={Uri.EscapeDataString("https://app.lotro.test")}"
            + $"&id_token_hint={IdToken}");
        // The cookie sign-out is not in the return value, so .Received() is the only proof.
        await authenticationService.Received(1).SignOutAsync(
            context,
            CookieAuthenticationDefaults.AuthenticationScheme,
            Arg.Any<AuthenticationProperties?>());
    }

    /// <summary>
    /// Through the real cookie handler. Neither a closed tab nor a token near its end may stop the revoke
    /// of the stored token: a refresh would leave it redeemed but still accepted for OpenIddict's reuse
    /// window (#964).
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LogoutAsync_ThroughTheRealCookieCheckWhenDroppedOrNearExpiry_RevokesOnlyTheStoredRefreshToken(
        bool browserDroppedTheRequest,
        bool accessTokenNearItsEnd)
    {
        RecordingAuthApi authApi = new();
        await using ServiceProvider provider = BuildRealAuthentication(authApi);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        HttpContext context = CreateSignOutRequest(
            scope.ServiceProvider,
            accessTokenExpiresAt: accessTokenNearItsEnd
                ? DateTimeOffset.UtcNow.AddSeconds(30)
                : DateTimeOffset.UtcNow.AddMinutes(4));
        if (browserDroppedTheRequest)
        {
            context.RequestAborted = new CancellationToken(canceled: true);
        }

        await AuthEndpointsExtensions.LogoutAsync(
            context,
            scope.ServiceProvider.GetRequiredService<SignInServerSignOut>());

        authApi.Requests.ShouldHaveSingleItem().ShouldBe($"{RevocationEndpoint} token={RefreshToken}");
    }

    [Theory]
    [InlineData("connection refused")]
    [InlineData("timed out")]
    [InlineData("503")]
    [InlineData("400")]
    [InlineData("unexpected exception")]
    public async Task LogoutAsync_WhenTheRevokeFails_StillSignsOutAndRedirectsToTheEndSessionPage(string failure)
    {
        StubHttpMessageHandler authApi = failure switch
        {
            "connection refused" => StubHttpMessageHandler.Throw(new HttpRequestException("Connection refused.")),
            "timed out" => StubHttpMessageHandler.Throw(new TaskCanceledException("The revoke timed out.")),
            "503" => StubHttpMessageHandler.RespondWith(HttpStatusCode.ServiceUnavailable, string.Empty),
            "unexpected exception" => StubHttpMessageHandler.Throw(new InvalidOperationException("A new handler failed.")),
            _ => StubHttpMessageHandler.RespondWith(HttpStatusCode.BadRequest, """{"error":"invalid_request"}""")
        };
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        HttpContext context = CreateSignedInContext(authenticationService, RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context, CreateSignOut(authApi));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldStartWith($"{Authority}/connect/logout?");
        await authenticationService.Received(1).SignOutAsync(
            context,
            CookieAuthenticationDefaults.AuthenticationScheme,
            Arg.Any<AuthenticationProperties?>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LogoutAsync_WhenTheCookieHoldsNoRefreshToken_RevokesNothingAndStillRedirects(string? refreshToken)
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), refreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context, CreateSignOut(authApi));

        authApi.LastRequest.ShouldBeNull();
        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldContain($"&id_token_hint={IdToken}");
    }

    [Fact]
    public async Task LogoutAsync_WhenThereIsNoSession_RevokesNothingAndRedirectsWithoutAHint()
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        authenticationService.AuthenticateAsync(Arg.Any<HttpContext>(), Arg.Any<string?>())
            .Returns(AuthenticateResult.NoResult());
        HttpContext context = CreateContextWith(authenticationService);
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("app.lotro.test");

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context, CreateSignOut(authApi));

        authApi.LastRequest.ShouldBeNull();
        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldNotContain("id_token_hint");
    }

    /// <summary>
    /// #1114: the address comes from the discovery document, wherever the sign-in server puts it.
    /// </summary>
    [Fact]
    public async Task LogoutAsync_WhenTheDiscoveryDocumentNamesAnotherEndSessionAddress_RedirectsThere()
    {
        const string endSessionEndpoint = "https://auth.lotro.test/oauth2/v9/end-session";
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(
                StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
                DiscoveryFrom(DiscoveryNaming(endSessionEndpoint))));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe(EndSessionUrlWithHint(endSessionEndpoint));
    }

    [Fact]
    public async Task LogoutAsync_WhenTheEndSessionAddressAlreadyHasAQuery_AddsTheParametersToIt()
    {
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(
                StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
                DiscoveryFrom(DiscoveryNaming($"{EndSessionEndpoint}?tenant=lotro"))));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe(
            $"{EndSessionEndpoint}?tenant=lotro&post_logout_redirect_uri={Uri.EscapeDataString("https://app.lotro.test")}"
            + $"&id_token_hint={IdToken}");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task LogoutAsync_WhenTheCookieHoldsABlankIdToken_RedirectsWithoutAHint(string idToken)
    {
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken, idToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context, CreateSignOut(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty)));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe(
            $"{EndSessionEndpoint}?post_logout_redirect_uri={Uri.EscapeDataString("https://app.lotro.test")}");
    }

    /// <summary>
    /// #1114: with no copy of the document and the sign-in server down, the session still ends here
    /// (ADR-0067 decision 3). The address is never made up.
    /// </summary>
    [Theory]
    [MemberData(nameof(AuthorityUnreachableFailures))]
    public async Task LogoutAsync_WhenTheDiscoveryDocumentCannotBeRead_SignsOutTheCookieRevokesNothingAndRedirectsHome(
        Exception discoveryFailure)
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        HttpContext context = CreateSignedInContext(authenticationService, RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context, CreateSignOut(authApi, DiscoveryFrom(FailingDiscovery(discoveryFailure))));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/");
        authApi.LastRequest.ShouldBeNull();
        // The cookie sign-out is not in the return value, so .Received() is the only proof.
        await authenticationService.Received(1).SignOutAsync(
            context,
            CookieAuthenticationDefaults.AuthenticationScheme,
            Arg.Any<AuthenticationProperties?>());
    }

    [Fact]
    public async Task LogoutAsync_WhenTheDiscoveryDocumentCannotBeRead_LogsOneWarning()
    {
        using CapturingLoggerProvider logs = new();
        using LoggerFactory loggerFactory = new([logs]);
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(
                StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
                DiscoveryFrom(FailingDiscovery(new HttpRequestException("Connection refused."))),
                logger: loggerFactory.CreateLogger<SignInServerSignOut>()));

        CapturingLoggerProvider.LogEntry entry = logs.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldBe(
            "The auth server's discovery document could not be read, so the sign-out skipped the auth server and ends on the home page.");
    }

    /// <summary>
    /// The hint names the user, and the website's own CSP blocks a sign-out form that ends anywhere but the
    /// authority's origin.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/connect/logout")]
    [InlineData("ftp://auth.lotro.test/connect/logout")]
    [InlineData("https://attacker.example/connect/logout")]
    [InlineData("https://auth.lotro.test.attacker.example/connect/logout")]
    [InlineData("http://auth.lotro.test/connect/logout")]
    [InlineData("https://auth.lotro.test:8443/connect/logout")]
    public async Task LogoutAsync_WhenTheDiscoveryDocumentNamesNoUsableEndSessionAddress_StillRevokesAndRedirectsHome(
        string? endSessionEndpoint)
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context, CreateSignOut(authApi, DiscoveryFrom(DiscoveryNaming(endSessionEndpoint))));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/");
        authApi.LastRequest.ShouldNotBeNull().RequestUri.ShouldBe(new Uri(RevocationEndpoint));
    }

    [Fact]
    public async Task LogoutAsync_WhenTheDiscoveryDocumentNamesNoUsableEndSessionAddress_LogsOneWarning()
    {
        using CapturingLoggerProvider logs = new();
        using LoggerFactory loggerFactory = new([logs]);
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(
                StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
                DiscoveryFrom(DiscoveryNaming("https://attacker.example/connect/logout")),
                logger: loggerFactory.CreateLogger<SignInServerSignOut>()));

        CapturingLoggerProvider.LogEntry entry = logs.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.Message.ShouldBe(
            "The auth server's discovery document has no usable end-session endpoint on the authority's origin, so the sign-out ends on the home page.");
    }

    [Fact]
    public async Task LogoutAsync_WhenTheDefaultPortIsWrittenOut_StillRedirectsToTheEndSessionPage()
    {
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(
                StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
                DiscoveryFrom(DiscoveryNaming("https://auth.lotro.test:443/connect/logout"))));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe(EndSessionUrlWithHint(EndSessionEndpoint));
    }

    [Fact]
    public async Task LogoutAsync_WhenThereIsNoConfigurationManager_RevokesNothingAndRedirectsHome()
    {
        StubHttpMessageHandler authApi = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty);
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(context, CreateSignOut(authApi, DiscoveryFrom(null)));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/");
        authApi.LastRequest.ShouldBeNull();
    }

    /// <summary>
    /// An exception would undo the sign-out: the error page drops the header that deletes the cookie.
    /// </summary>
    [Fact]
    public async Task LogoutAsync_WhenTheOidcOptionsCannotBeBuilt_StillSignsOutTheCookieAndRedirectsHome()
    {
        IOptionsMonitor<OpenIdConnectOptions> optionsMonitor = Substitute.For<IOptionsMonitor<OpenIdConnectOptions>>();
        optionsMonitor.Get(OpenIdConnectDefaults.AuthenticationScheme)
            .Returns(_ => throw new OptionsValidationException(
                OpenIdConnectDefaults.AuthenticationScheme, typeof(OpenIdConnectOptions), ["The options are invalid."]));
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        HttpContext context = CreateSignedInContext(authenticationService, RefreshToken);

        IResult result = await AuthEndpointsExtensions.LogoutAsync(
            context,
            CreateSignOut(
                StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
                new SignInServerDiscovery(optionsMonitor)));

        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/");
        await authenticationService.Received(1).SignOutAsync(
            context,
            CookieAuthenticationDefaults.AuthenticationScheme,
            Arg.Any<AuthenticationProperties?>());
    }

    /// <summary>
    /// The sign-out request waits for the sign-in server, but never past the time limit, even if the
    /// configuration manager ignores the token.
    /// </summary>
    [Fact]
    public async Task LogoutAsync_WhenTheDiscoveryDocumentNeverArrives_RedirectsHomeExactlyAtTheTimeLimit()
    {
        FakeTimeProvider time = new();
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);
        SignInServerSignOut signOut = CreateSignOut(
            StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, string.Empty),
            DiscoveryFrom(DiscoveryAnsweringWith(new TaskCompletionSource<OpenIdConnectConfiguration>().Task)),
            time);

        Task<IResult> logout = AuthEndpointsExtensions.LogoutAsync(context, signOut);
        time.Advance(RefreshTokenRevoker.TimeLimit - TimeSpan.FromTicks(1));
        bool finishedBeforeTheLimit = logout.IsCompleted;
        time.Advance(TimeSpan.FromTicks(1));
        IResult result = await logout.WaitAsync(TestTimeout);

        finishedBeforeTheLimit.ShouldBeFalse();
        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/");
    }

    /// <summary>
    /// #1114: the read and the revoke share one time limit, so a slow sign-in server holds the sign-out
    /// once, not once per call.
    /// </summary>
    [Fact]
    public async Task LogoutAsync_WhenTheDiscoveryDocumentIsSlowAndTheRevokeHangs_FinishesAtOneTimeLimit()
    {
        TaskCompletionSource<OpenIdConnectConfiguration> discoveryAnswer =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        HangingAuthApi authApi = new();
        FakeTimeProvider time = new();
        HttpContext context = CreateSignedInContext(Substitute.For<IAuthenticationService>(), RefreshToken);
        SignInServerSignOut signOut = CreateSignOut(authApi, DiscoveryFrom(DiscoveryAnsweringWith(discoveryAnswer.Task)), time);

        Task<IResult> logout = AuthEndpointsExtensions.LogoutAsync(context, signOut);
        time.Advance(TimeSpan.FromSeconds(3));
        discoveryAnswer.SetResult(new OpenIdConnectConfiguration
        {
            RevocationEndpoint = RevocationEndpoint,
            EndSessionEndpoint = EndSessionEndpoint
        });
        await authApi.RequestStarted.Task.WaitAsync(TestTimeout);
        time.Advance(RefreshTokenRevoker.TimeLimit - TimeSpan.FromSeconds(3) - TimeSpan.FromTicks(1));
        bool finishedBeforeTheLimit = logout.IsCompleted;
        time.Advance(TimeSpan.FromTicks(1));
        IResult result = await logout.WaitAsync(TestTimeout);

        finishedBeforeTheLimit.ShouldBeFalse();
        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe(EndSessionUrlWithHint(EndSessionEndpoint));
    }

    /// <summary>
    /// The frontend's own registration. Only the boundaries are swapped: the auth API's transport, its
    /// discovery document and the host environment.
    /// </summary>
    private static ServiceProvider BuildRealAuthentication(HttpMessageHandler authApi)
    {
        IHostEnvironment environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Production");

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(environment);
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddSingleton(CreateAuthSystemOptions());
        services.AddSingleton(Substitute.For<IDeadSessionRegistry>());
        services.AddSingleton(Substitute.For<ISessionExpiryNotice>());
        services.AddFrontendAuthentication();
        services.AddHttpClient<ITokenEndpointClient, TokenEndpointClient>()
            .ConfigurePrimaryHttpMessageHandler(() => authApi);
        services.PostConfigure<OpenIdConnectOptions>(
            OpenIdConnectDefaults.AuthenticationScheme,
            options => options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                new OpenIdConnectConfiguration
                {
                    Issuer = Authority,
                    RevocationEndpoint = RevocationEndpoint,
                    EndSessionEndpoint = EndSessionEndpoint
                }));

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// A real protected session cookie. Its access token is not signed, so any check of it would end the
    /// session.
    /// </summary>
    private static HttpContext CreateSignOutRequest(
        IServiceProvider requestServices,
        DateTimeOffset accessTokenExpiresAt,
        string path = AuthenticationDependencyInjectionExtensions.LogoutPath)
    {
        AuthenticationProperties properties = new();
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = "not-a-signed-token" },
            new AuthenticationToken { Name = "refresh_token", Value = RefreshToken },
            new AuthenticationToken { Name = "id_token", Value = IdToken },
            new AuthenticationToken
            {
                Name = "expires_at",
                Value = accessTokenExpiresAt.ToString("o", CultureInfo.InvariantCulture)
            }
        ]);
        ClaimsPrincipal principal = new(new ClaimsIdentity(
            [new Claim("sub", "user-1")], CookieAuthenticationDefaults.AuthenticationScheme));
        CookieAuthenticationOptions cookieOptions = requestServices
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        string protectedTicket = cookieOptions.TicketDataFormat.Protect(
            new AuthenticationTicket(principal, properties, CookieAuthenticationDefaults.AuthenticationScheme));

        DefaultHttpContext context = new() { RequestServices = requestServices };
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("app.lotro.test");
        context.Request.Path = path;
        context.Request.Headers.Cookie = $"{cookieOptions.Cookie.Name}={protectedTicket}";
        return context;
    }

    private static HttpContext CreateSignedInContext(
        IAuthenticationService authenticationService,
        string? refreshToken,
        string idToken = IdToken)
    {
        List<AuthenticationToken> tokens = [new AuthenticationToken { Name = "id_token", Value = idToken }];
        if (refreshToken is not null)
        {
            tokens.Add(new AuthenticationToken { Name = "refresh_token", Value = refreshToken });
        }

        AuthenticationProperties properties = new();
        properties.StoreTokens(tokens);
        ClaimsPrincipal principal = new(new ClaimsIdentity([new Claim("sub", "user-1")], authenticationType: "Cookies"));
        authenticationService.AuthenticateAsync(Arg.Any<HttpContext>(), Arg.Any<string?>())
            .Returns(AuthenticateResult.Success(new AuthenticationTicket(principal, properties, "Cookies")));

        HttpContext context = CreateContextWith(authenticationService);
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("app.lotro.test");
        return context;
    }

    private static IOptions<AuthSystemSettings> CreateAuthSystemOptions() =>
        Microsoft.Extensions.Options.Options.Create(new AuthSystemSettings
        {
            BaseUrl = Authority + "/",
            Authority = Authority,
            ClientId = "lotrokoniecdev-web",
            CallbackPath = "/callback",
            SignedOutCallbackPath = "/signout-callback-oidc",
            Scopes = ["openid", "email", "profile"]
        });

    /// <summary>The real revoker and token client, with the auth API and its discovery document stubbed.</summary>
    private static RefreshTokenRevoker CreateRevoker(
        HttpMessageHandler authApi,
        SignInServerDiscovery? discovery = null,
        TimeProvider? timeProvider = null)
    {
        SignInServerDiscovery signInServerDiscovery = discovery ?? DiscoveryFrom(DiscoveryNaming(EndSessionEndpoint));
        TokenEndpointClient tokenEndpointClient = new(
            new HttpClient(authApi),
            CreateAuthSystemOptions(),
            signInServerDiscovery,
            timeProvider ?? TimeProvider.System,
            NullLogger<TokenEndpointClient>.Instance);

        return new RefreshTokenRevoker(
            tokenEndpointClient,
            signInServerDiscovery,
            timeProvider ?? TimeProvider.System,
            NullLogger<RefreshTokenRevoker>.Instance);
    }

    private static SignInServerSignOut CreateSignOut(HttpMessageHandler authApi) =>
        CreateSignOut(authApi, DiscoveryFrom(DiscoveryNaming(EndSessionEndpoint)));

    /// <summary>The real sign-out, revoker and token client, with the auth API and its discovery document stubbed.</summary>
    private static SignInServerSignOut CreateSignOut(
        HttpMessageHandler authApi,
        SignInServerDiscovery discovery,
        TimeProvider? timeProvider = null,
        ILogger<SignInServerSignOut>? logger = null) => new(
        CreateRevoker(authApi, discovery, timeProvider),
        discovery,
        CreateAuthSystemOptions(),
        timeProvider ?? TimeProvider.System,
        logger ?? NullLogger<SignInServerSignOut>.Instance);

    private static SignInServerDiscovery DiscoveryFrom(IConfigurationManager<OpenIdConnectConfiguration>? configurationManager) =>
        new(CreateOptionsMonitor(configurationManager));

    private static IConfigurationManager<OpenIdConnectConfiguration> DiscoveryNaming(string? endSessionEndpoint) =>
        new StaticConfigurationManager<OpenIdConnectConfiguration>(new OpenIdConnectConfiguration
        {
            RevocationEndpoint = RevocationEndpoint,
            EndSessionEndpoint = endSessionEndpoint
        });

    private static IConfigurationManager<OpenIdConnectConfiguration> FailingDiscovery(Exception failure)
    {
        IConfigurationManager<OpenIdConnectConfiguration> configurationManager =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        configurationManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OpenIdConnectConfiguration>(failure));
        return configurationManager;
    }

    private static IConfigurationManager<OpenIdConnectConfiguration> DiscoveryAnsweringWith(
        Task<OpenIdConnectConfiguration> answer)
    {
        IConfigurationManager<OpenIdConnectConfiguration> configurationManager =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        configurationManager.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(answer);
        return configurationManager;
    }

    private static string EndSessionUrlWithHint(string endSessionEndpoint) =>
        $"{endSessionEndpoint}?post_logout_redirect_uri={Uri.EscapeDataString("https://app.lotro.test")}"
        + $"&id_token_hint={IdToken}";

    /// <summary>A sign-in server that took the revoke and never answers. Only cancellation ends the wait.</summary>
    private sealed class HangingAuthApi : HttpMessageHandler
    {
        public TaskCompletionSource RequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    /// <summary>Records every call to the auth API as "address body" and answers each with 200.</summary>
    private sealed class RecordingAuthApi : HttpMessageHandler
    {
        private readonly List<string> _requests = [];

        public IReadOnlyList<string> Requests => _requests;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            string token = HttpUtility.ParseQueryString(body)["token"] ?? string.Empty;
            _requests.Add($"{request.RequestUri} token={token}");
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static DefaultHttpContext CreateScriptRequest(string path, string query)
    {
        DefaultHttpContext context = new();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        context.Request.Headers.Accept = "text/html; blazor-enhanced-nav=on";
        return context;
    }

    private static HttpContext CreateContextWith(IAuthenticationService authenticationService)
    {
        ServiceCollection services = new();
        services.AddSingleton(authenticationService);
        return new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };
    }

    private static IOptionsMonitor<OpenIdConnectOptions> CreateOptionsMonitor(
        IConfigurationManager<OpenIdConnectConfiguration>? configurationManager)
    {
        IOptionsMonitor<OpenIdConnectOptions> optionsMonitor =
            Substitute.For<IOptionsMonitor<OpenIdConnectOptions>>();
        optionsMonitor.Get(OpenIdConnectDefaults.AuthenticationScheme)
            .Returns(new OpenIdConnectOptions { ConfigurationManager = configurationManager });
        return optionsMonitor;
    }

    private static SignInAvailability CreateSignInAvailability(
        IConfigurationManager<OpenIdConnectConfiguration>? configurationManager) =>
        new(DiscoveryFrom(configurationManager), NullLogger<SignInAvailability>.Instance);

    private static IConfigurationManager<OpenIdConnectConfiguration> CreateReachableConfigurationManager()
    {
        IConfigurationManager<OpenIdConnectConfiguration> configurationManager =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        configurationManager.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new OpenIdConnectConfiguration()));
        return configurationManager;
    }
}

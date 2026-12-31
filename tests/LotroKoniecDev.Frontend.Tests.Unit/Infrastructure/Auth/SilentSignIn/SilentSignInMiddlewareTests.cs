using LotroKoniecDev.Frontend.Components.Pages.Terms;
using LotroKoniecDev.Frontend.Infrastructure.Auth;
using LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;
using LotroKoniecDev.Frontend.Tests.Unit.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Auth.SilentSignIn;

/// <summary>
/// The cases no request can reach through the whole website. The rest of the flow is tested through the
/// real host in <c>Frontend.Tests.Integration</c>.
/// </summary>
public sealed class SilentSignInMiddlewareTests
{
    /// <summary>A real-time guard, so a broken time limit fails the test instead of hanging the run.</summary>
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Routing answers 404 to such a path, so this is the last guard: the script opens whatever the header
    /// says.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_ScriptNavigationToAPathThatNamesAnotherSite_SendsTheBrowserHome()
    {
        DefaultHttpContext context = CreatePageRequest("//evil.example/translations");
        context.Request.Headers.Accept = "text/html; blazor-enhanced-nav=on";
        SilentSignInMiddleware middleware = CreateMiddleware(
            _ => Task.CompletedTask,
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>(),
            TimeProvider.System);

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status204NoContent);
        context.Response.Headers["blazor-enhanced-nav-redirect-location"].ToString().ShouldBe("/");
    }

    /// <summary>
    /// The same last guard for a full page load: the sign-in must come back to a page of this site.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_PageLoadOfAPathThatNamesAnotherSite_AsksTheSignInToComeBackHome()
    {
        string? comesBackTo = null;
        IAuthenticationService authenticationService = Substitute.For<IAuthenticationService>();
        authenticationService.ChallengeAsync(
                Arg.Any<HttpContext>(),
                OpenIdConnectDefaults.AuthenticationScheme,
                Arg.Do<AuthenticationProperties?>(properties => comesBackTo = properties?.RedirectUri))
            .Returns(Task.CompletedTask);
        DefaultHttpContext context = CreatePageRequest("//evil.example/translations");
        context.RequestServices = new ServiceCollection()
            .AddSingleton(authenticationService)
            .BuildServiceProvider();
        IConfigurationManager<OpenIdConnectConfiguration> workingServer =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        workingServer.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new OpenIdConnectConfiguration());
        SilentSignInMiddleware middleware = CreateMiddleware(_ => Task.CompletedTask, workingServer, TimeProvider.System);

        await middleware.InvokeAsync(context);

        comesBackTo.ShouldBe("/");
    }

    /// <summary>A sign-in server that hangs must not hold a page that needs no sign-in.</summary>
    [Fact]
    public async Task InvokeAsync_WhenTheDiscoveryDocumentNeverArrives_ShowsThePageExactlyAtTheTimeLimit()
    {
        bool isPageShown = false;
        FakeTimeProvider time = new();
        IConfigurationManager<OpenIdConnectConfiguration> hangingServer =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        hangingServer.GetConfigurationAsync(Arg.Any<CancellationToken>())
            .Returns(new TaskCompletionSource<OpenIdConnectConfiguration>().Task);
        SilentSignInMiddleware middleware = CreateMiddleware(
            _ =>
            {
                isPageShown = true;
                return Task.CompletedTask;
            },
            hangingServer,
            time);

        Task request = middleware.InvokeAsync(CreatePageRequest("/regulamin"));
        time.Advance(SilentSignInMiddleware.DiscoveryTimeLimit - TimeSpan.FromTicks(1));
        bool isPageShownBeforeTheLimit = isPageShown;
        time.Advance(TimeSpan.FromTicks(1));
        await request.WaitAsync(TestTimeout);

        isPageShownBeforeTheLimit.ShouldBeFalse();
        isPageShown.ShouldBeTrue();
    }

    /// <summary>
    /// A closed tab is no outage, so nobody has to look at the log (#977), and nobody reads the page.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenTheBrowserLeavesWhileTheDiscoveryDocumentLoads_LogsNoOutageAndShowsNoPage()
    {
        bool isPageShown = false;
        TaskCompletionSource<OpenIdConnectConfiguration> document = new();
        IConfigurationManager<OpenIdConnectConfiguration> slowServer =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        slowServer.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(document.Task);
        using CapturingLoggerProvider log = new();
        using LoggerFactory loggerFactory = new([log]);
        using CancellationTokenSource browser = new();
        DefaultHttpContext context = CreatePageRequest("/regulamin");
        context.RequestAborted = browser.Token;
        context.RequestServices = new ServiceCollection()
            .AddSingleton(Substitute.For<IAuthenticationService>())
            .BuildServiceProvider();
        SilentSignInMiddleware middleware = CreateMiddleware(
            _ =>
            {
                isPageShown = true;
                return Task.CompletedTask;
            },
            slowServer,
            new FakeTimeProvider(),
            loggerFactory.CreateLogger<SilentSignInMiddleware>());

        Task request = middleware.InvokeAsync(context);
        await browser.CancelAsync();
        document.SetResult(new OpenIdConnectConfiguration());
        await request.WaitAsync(TestTimeout);

        isPageShown.ShouldBeFalse();
        log.Entries.ShouldBeEmpty();
    }

    /// <summary>
    /// A form post must never turn into a redirect that loses the form. The sign-in server answers here, so
    /// only the method keeps the post on this site.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_FormPostToAPublicPage_PassesItOn()
    {
        bool isPassedOn = false;
        DefaultHttpContext context = CreatePageRequest("/regulamin");
        context.Request.Method = HttpMethods.Post;
        context.RequestServices = new ServiceCollection()
            .AddSingleton(Substitute.For<IAuthenticationService>())
            .BuildServiceProvider();
        IConfigurationManager<OpenIdConnectConfiguration> workingServer =
            Substitute.For<IConfigurationManager<OpenIdConnectConfiguration>>();
        workingServer.GetConfigurationAsync(Arg.Any<CancellationToken>()).Returns(new OpenIdConnectConfiguration());
        SilentSignInMiddleware middleware = CreateMiddleware(
            _ =>
            {
                isPassedOn = true;
                return Task.CompletedTask;
            },
            workingServer,
            TimeProvider.System);

        await middleware.InvokeAsync(context);

        isPassedOn.ShouldBeTrue();
        context.Response.Headers.ShouldBeEmpty();
    }

    private static DefaultHttpContext CreatePageRequest(string path)
    {
        DefaultHttpContext context = new();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = path;
        context.Request.Headers.Cookie = $"{RememberedSignInCookie.Name}=1";
        context.SetEndpoint(new Endpoint(
            requestDelegate: null,
            new EndpointMetadataCollection(new ComponentTypeMetadata(typeof(Terms))),
            displayName: null));
        return context;
    }

    private static SilentSignInMiddleware CreateMiddleware(
        RequestDelegate next,
        IConfigurationManager<OpenIdConnectConfiguration> signInServer,
        TimeProvider timeProvider,
        ILogger<SilentSignInMiddleware>? logger = null)
    {
        IOptionsMonitor<OpenIdConnectOptions> optionsMonitor = Substitute.For<IOptionsMonitor<OpenIdConnectOptions>>();
        optionsMonitor.Get(OpenIdConnectDefaults.AuthenticationScheme)
            .Returns(new OpenIdConnectOptions { ConfigurationManager = signInServer });

        return new SilentSignInMiddleware(
            next,
            new SignInServerDiscovery(optionsMonitor),
            timeProvider,
            logger ?? NullLogger<SilentSignInMiddleware>.Instance);
    }
}

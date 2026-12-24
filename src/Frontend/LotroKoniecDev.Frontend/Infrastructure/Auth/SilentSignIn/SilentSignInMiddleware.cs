using LotroKoniecDev.Frontend.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;

/// <summary>
/// Signs a returning user in with no click (ADR-0086). A public page asks for no login, so without this it
/// shows a remembered user signed out once the website session ends. The browser goes to the sign-in
/// server with the standard <c>prompt=none</c> and comes back signed in, or signed out with no error.
/// </summary>
internal sealed partial class SilentSignInMiddleware
{
    /// <summary>A page view waits for this call.</summary>
    internal static readonly TimeSpan DiscoveryTimeLimit = TimeSpan.FromSeconds(2);

    /// <summary>What Blazor's script sends when it loads the next page without leaving this one.</summary>
    internal const string EnhancedNavigationAccept = "text/html; blazor-enhanced-nav=on";

    internal const string EnhancedNavigationHeader = "blazor-enhanced-nav";
    internal const string EnhancedNavigationRedirectHeader = "blazor-enhanced-nav-redirect-location";

    /// <summary>
    /// Pages that report on a sign-in or an error. The error pages also run a second time for another
    /// address, and a sign-in started there would come back to the error page.
    /// </summary>
    private static readonly PathString[] SkippedPaths = ["/auth", "/Error", "/not-found", "/bad-request"];

    private readonly RequestDelegate _next;
    private readonly SignInServerDiscovery _signInServerDiscovery;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SilentSignInMiddleware> _logger;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsPageViewOfARememberedVisitor(context))
        {
            await _next(context);
            return;
        }

        string wantedPage = LocalReturnUrl.Sanitize(context.Request.GetEncodedPathAndQuery()) ?? "/";

        if (IsEnhancedNavigation(context.Request))
        {
            AnswerWithAFullPageLoad(context.Response, wantedPage);
            return;
        }

        if (!await HasTheSignInAddressAsync())
        {
            await _next(context);
            return;
        }

        // The browser may drop the answer of a page it loads ahead of time, so there the cookie goes only
        // when the visitor comes back with no sign-in.
        if (!SpeculativeLoad.Is(context.Request))
        {
            RememberedSignInCookie.Delete(context);
        }

        OpenIdConnectChallengeProperties properties = new()
        {
            RedirectUri = wantedPage,
            Prompt = OpenIdConnectPrompt.None
        };
        SilentSignInMark.AddTo(properties);
        await context.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, properties);
    }

    public SilentSignInMiddleware(
        RequestDelegate next,
        SignInServerDiscovery signInServerDiscovery,
        TimeProvider timeProvider,
        ILogger<SilentSignInMiddleware> logger)
    {
        _next = next;
        _signInServerDiscovery = signInServerDiscovery;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private static bool IsPageViewOfARememberedVisitor(HttpContext context) =>
        HttpMethods.IsGet(context.Request.Method)
        && context.User.Identity is not { IsAuthenticated: true }
        && RememberedSignInCookie.IsSet(context)
        && context.GetEndpoint()?.Metadata.GetMetadata<ComponentTypeMetadata>() is not null
        && !SkippedPaths.Any(path => context.Request.Path.StartsWithSegments(path));

    /// <summary>The same exact check the framework makes.</summary>
    private static bool IsEnhancedNavigation(HttpRequest request) =>
        request.Headers.Accept is [EnhancedNavigationAccept];

    /// <summary>
    /// A fetch from a script does not carry the sign-in server's cookie, so the silent sign-in needs a page
    /// load of its own. This is the answer the framework gives when a page redirects to another site.
    /// Without the first header the script also loads the page in full, but it never stops when the address
    /// has a "#" in it.
    /// </summary>
    private static void AnswerWithAFullPageLoad(HttpResponse response, string wantedPage)
    {
        response.StatusCode = StatusCodes.Status204NoContent;
        response.Headers[EnhancedNavigationHeader] = "allow";
        response.Headers[EnhancedNavigationRedirectHeader] = wantedPage;
        response.Headers[HeaderNames.CacheControl] = "no-store";
    }

    /// <summary>
    /// With no copy of the discovery document the challenge cannot build its redirect (#1153). The limit is
    /// not tied to the request, so a browser that left does not look like an outage.
    /// </summary>
    private async Task<bool> HasTheSignInAddressAsync()
    {
        using CancellationTokenSource timeLimit = new(DiscoveryTimeLimit, _timeProvider);
        SignInServerDiscoveryResult discovery = await _signInServerDiscovery.ReadAsync(timeLimit.Token);
        if (discovery.Configuration is not null)
        {
            return true;
        }

        LogNoDiscoveryDocument(_logger, discovery.Failure);
        return false;
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "The sign-in server's discovery document could not be read, so a returning user sees the page signed out.")]
    private static partial void LogNoDiscoveryDocument(ILogger logger, Exception? exception);
}

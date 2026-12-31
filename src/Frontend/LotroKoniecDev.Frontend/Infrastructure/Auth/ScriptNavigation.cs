using LotroKoniecDev.Frontend.Infrastructure.Security;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.Frontend.Infrastructure.Auth;

/// <summary>
/// A page change that Blazor's script makes with a fetch, without leaving the open page. A fetch cannot go
/// through the sign-in server, so every way there first asks the browser for a full page load (ADR-0087).
/// </summary>
internal static class ScriptNavigation
{
    /// <summary>What the script sends when it loads the next page.</summary>
    internal const string AcceptHeader = "text/html; blazor-enhanced-nav=on";

    internal const string AllowedHeader = "blazor-enhanced-nav";
    internal const string LocationHeader = "blazor-enhanced-nav-redirect-location";

    /// <summary>The same exact check the framework makes.</summary>
    internal static bool Is(HttpRequest request) =>
        request.Headers.Accept is [AcceptHeader];

    /// <summary>
    /// The browser then loads this same address in full. These are the headers the framework sends when a page
    /// redirects to another site. Without them the script never stops on an address with a "#" in it.
    /// </summary>
    internal static void AnswerWithAFullPageLoad(HttpContext context)
    {
        HttpResponse response = context.Response;
        response.StatusCode = StatusCodes.Status204NoContent;
        response.Headers[AllowedHeader] = "allow";
        response.Headers[LocationHeader] = LocalReturnUrl.Sanitize(context.Request.GetEncodedPathAndQuery()) ?? "/";
        response.Headers[HeaderNames.CacheControl] = "no-store";
    }
}

using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LotroKoniecDev.Frontend.Tests.Integration.Shared;

/// <summary>
/// The session cookie, protected with the host's own keys. By default its access token is far from expiry,
/// so the cookie check never calls the sign-in server. The token is opaque to the website, so any text
/// serves.
/// </summary>
public static class SignedInSession
{
    public const string CookieName = ".lotrokoniecdev.auth";
    public const string Subject = "11111111-1111-1111-1111-111111111111";
    public const string UserName = "Anna";

    private static readonly TimeSpan FarFromExpiry = TimeSpan.FromMinutes(5);

    /// <summary>A browser that already carries the session cookie.</summary>
    public static CookieJarBrowser OpenBrowser(WebApplicationFactory<Program> host) =>
        OpenBrowser(host, FarFromExpiry);

    /// <summary>
    /// Less than a minute left makes the next request renew the access token.
    /// </summary>
    public static CookieJarBrowser OpenBrowser(WebApplicationFactory<Program> host, TimeSpan accessTokenTimeLeft)
    {
        CookieJarBrowser browser = new(host);
        browser.SetCookie(CookieName, ProtectedTicket(host, Subject, accessTokenTimeLeft));
        return browser;
    }

    public static string ProtectedTicket(WebApplicationFactory<Program> host) =>
        ProtectedTicket(host, Subject, FarFromExpiry);

    /// <summary>The session of another account, for example one signed in later in a second tab.</summary>
    public static string ProtectedTicket(WebApplicationFactory<Program> host, string subject) =>
        ProtectedTicket(host, subject, FarFromExpiry);

    /// <summary>The session of an account with a role, as the sign-in server names it in the ID token.</summary>
    public static string ProtectedTicketWithRole(WebApplicationFactory<Program> host, string role) =>
        ProtectedTicket(host, Subject, PropertiesWithTokens(FarFromExpiry), new Claim("role", role));

    /// <summary>
    /// A session that ran out a minute ago. The cookie has no end date of its own, so a browser still sends it.
    /// </summary>
    public static string RunOutTicket(WebApplicationFactory<Program> host)
    {
        AuthenticationProperties properties = PropertiesWithTokens(FarFromExpiry);
        properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        return ProtectedTicket(host, Subject, properties);
    }

    /// <summary>A session with no tokens. The cookie check ends it on the next request (#1026).</summary>
    public static string TicketWithNoTokens(WebApplicationFactory<Program> host) =>
        ProtectedTicket(host, Subject, new AuthenticationProperties());

    private static string ProtectedTicket(
        WebApplicationFactory<Program> host,
        string subject,
        TimeSpan accessTokenTimeLeft) =>
        ProtectedTicket(host, subject, PropertiesWithTokens(accessTokenTimeLeft));

    private static string ProtectedTicket(
        WebApplicationFactory<Program> host,
        string subject,
        AuthenticationProperties properties,
        params Claim[] moreClaims)
    {
        ClaimsPrincipal user = new(new ClaimsIdentity(
            [new Claim("sub", subject), new Claim("name", UserName), .. moreClaims],
            authenticationType: OpenIdConnectDefaults.AuthenticationScheme,
            nameType: "name",
            roleType: "role"));

        CookieAuthenticationOptions cookieOptions = host.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);

        return cookieOptions.TicketDataFormat.Protect(
            new AuthenticationTicket(user, properties, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    private static AuthenticationProperties PropertiesWithTokens(TimeSpan accessTokenTimeLeft)
    {
        AuthenticationProperties properties = new();
        properties.StoreTokens(
        [
            new AuthenticationToken { Name = "access_token", Value = "opaque-access-token" },
            new AuthenticationToken { Name = "refresh_token", Value = "opaque-refresh-token" },
            new AuthenticationToken
            {
                Name = "expires_at",
                Value = DateTimeOffset.UtcNow.Add(accessTokenTimeLeft).ToString("o", CultureInfo.InvariantCulture)
            }
        ]);

        return properties;
    }
}

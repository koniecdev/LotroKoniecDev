namespace LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;

/// <summary>
/// Says that the sign-in server remembers this browser ("Zapamiętaj mnie"), so a visitor with no website
/// session is worth one silent sign-in (ADR-0087). It carries no personal data. It works once: the silent
/// sign-in deletes it, and only a finished sign-in writes it again. So a sign-in server that is down
/// costs one page, not every page.
/// </summary>
internal static class RememberedSignInCookie
{
    internal const string Name = ".lotrokoniecdev.remembered-sign-in";
    private const string Value = "1";

    /// <summary>As long as the sign-in server's own cookie, and both start again at each sign-in.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    internal static bool IsSet(HttpContext httpContext) =>
        httpContext.Request.Cookies.TryGetValue(Name, out string? value) && value == Value;

    internal static void Write(HttpContext httpContext) =>
        httpContext.Response.Cookies.Append(Name, Value, BuildOptions(httpContext.Request.IsHttps, Lifetime));

    internal static void Delete(HttpContext httpContext)
    {
        if (httpContext.Request.Cookies.ContainsKey(Name))
        {
            httpContext.Response.Cookies.Delete(Name, BuildOptions(httpContext.Request.IsHttps, lifetime: null));
        }
    }

    // Secure follows the request scheme, so the cookie still works on the plain-http dev profile. It
    // carries nothing sensitive.
    private static CookieOptions BuildOptions(bool isHttps, TimeSpan? lifetime) => new()
    {
        Path = "/",
        HttpOnly = true,
        Secure = isHttps,
        SameSite = SameSiteMode.Lax,
        MaxAge = lifetime,
        IsEssential = true
    };
}

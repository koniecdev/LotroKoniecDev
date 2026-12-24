namespace LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;

/// <summary>
/// A page the browser loads before the visitor opens it. Browsers mark such a request, and every redirect
/// it follows, with the standard <c>Sec-Purpose</c> header.
/// </summary>
internal static class SpeculativeLoad
{
    internal const string HeaderName = "Sec-Purpose";

    internal static bool Is(HttpRequest request) => request.Headers.ContainsKey(HeaderName);
}

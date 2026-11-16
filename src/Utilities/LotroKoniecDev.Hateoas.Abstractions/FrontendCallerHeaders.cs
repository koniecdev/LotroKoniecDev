namespace LotroKoniecDev.Hateoas.Abstractions;

/// <summary>
/// The frontend adds <see cref="Key"/> and <see cref="ClientAddress"/> to every call it makes to the auth
/// API and the TMS API while serving a visitor (ADR-0054), and <see cref="ClientUserAgent"/> to its calls
/// to the auth API only. Without the per-environment <see cref="Key"/>, the API ignores the visitor's
/// values. Both APIs and the frontend read this one copy, so the ends cannot drift.
/// </summary>
public static class FrontendCallerHeaders
{
    public const string Key = "X-LOTRO-Frontend-Key";

    public const string ClientAddress = "X-LOTRO-Client-Address";

    /// <summary>
    /// The visitor's browser, which a security event records (ADR-0075). Printable ASCII only, at most
    /// <see cref="ClientUserAgentMaxLength"/> characters.
    /// </summary>
    public const string ClientUserAgent = "X-LOTRO-Client-User-Agent";

    public const int ClientUserAgentMaxLength = 512;
}

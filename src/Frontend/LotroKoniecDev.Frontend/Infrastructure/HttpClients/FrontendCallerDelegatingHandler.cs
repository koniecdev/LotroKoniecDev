using LotroKoniecDev.Hateoas.Abstractions;

namespace LotroKoniecDev.Frontend.Infrastructure.HttpClients;

/// <summary>
/// Sends the visitor's address next to the environment's key, so the API does not meter all visitors as
/// this one container (ADR-0054). The address is the one <c>UseForwardedHeaders</c> resolved from Caddy,
/// so a visitor cannot choose it. A call outside a request, or a client with no key, sends no header.
/// </summary>
/// <remarks>
/// On the auth client it also sends the visitor's browser, which the sign-in server records in a security
/// event (ADR-0075). Only that client: no other service reads it, so sending it there would serve no
/// purpose.
/// </remarks>
internal sealed class FrontendCallerDelegatingHandler : DelegatingHandler
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string? _callerKey;
    private readonly bool _forwardUserAgent;

    public FrontendCallerDelegatingHandler(
        IHttpContextAccessor httpContextAccessor,
        string? callerKey,
        bool forwardUserAgent = false)
    {
        _httpContextAccessor = httpContextAccessor;
        _callerKey = callerKey;
        _forwardUserAgent = forwardUserAgent;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_callerKey)
            && _httpContextAccessor.HttpContext is { Connection.RemoteIpAddress: { } visitorAddress } httpContext)
        {
            request.Headers.Add(FrontendCallerHeaders.Key, _callerKey);
            request.Headers.Add(FrontendCallerHeaders.ClientAddress, visitorAddress.ToString());

            if (_forwardUserAgent && ForwardableUserAgent(httpContext) is { } userAgent)
            {
                request.Headers.TryAddWithoutValidation(FrontendCallerHeaders.ClientUserAgent, userAgent);
            }
        }

        return base.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// HttpClient refuses a header value with a line break or any non-ASCII character (ADR-0054 §6), and
    /// the visitor writes this one, so only printable ASCII goes out, cut to the agreed length.
    /// </summary>
    private static string? ForwardableUserAgent(HttpContext httpContext)
    {
        string userAgent = httpContext.Request.Headers.UserAgent.ToString();
        string printable = string.Concat(userAgent.Where(character => character is >= ' ' and <= '~')).Trim();
        if (printable.Length == 0)
        {
            return null;
        }

        return printable.Length > FrontendCallerHeaders.ClientUserAgentMaxLength
            ? printable[..FrontendCallerHeaders.ClientUserAgentMaxLength].TrimEnd()
            : printable;
    }
}

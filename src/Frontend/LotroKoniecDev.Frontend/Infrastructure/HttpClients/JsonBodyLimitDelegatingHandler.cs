using System.Net;
using System.Net.Http.Json;

namespace LotroKoniecDev.Frontend.Infrastructure.HttpClients;

/// <summary>
/// Refuses a JSON body over the API's limit before it leaves. The API would close the connection while the
/// website still sends, and the resilience handler would take that for an API that does not answer. A file
/// upload passes, because an endpoint that takes a file has its own limit.
/// </summary>
internal sealed partial class JsonBodyLimitDelegatingHandler : DelegatingHandler
{
    private readonly long _maxBodyBytes;
    private readonly ILogger<JsonBodyLimitDelegatingHandler> _logger;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.Content is JsonContent body)
        {
            // JSON has no length until it is written.
            await body.LoadIntoBufferAsync(cancellationToken);

            if (body.Headers.ContentLength is { } length && length > _maxBodyBytes)
            {
                string endpoint = HttpClientsDependencyInjectionExtensions.EndpointOf(request);
                LogRefused(_logger, endpoint, length, _maxBodyBytes);
                return new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge) { RequestMessage = request };
            }
        }

        return await base.SendAsync(request, cancellationToken);
    }

    public JsonBodyLimitDelegatingHandler(long maxBodyBytes, ILogger<JsonBodyLimitDelegatingHandler> logger)
    {
        _maxBodyBytes = maxBodyBytes;
        _logger = logger;
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Refused a body of {BodyBytes} bytes for {Endpoint} before it was sent: the API reads at most {MaxBodyBytes}.")]
    private static partial void LogRefused(ILogger logger, string endpoint, long bodyBytes, long maxBodyBytes);
}

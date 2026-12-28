using System.Net;
using System.Net.Http.Json;

namespace LotroKoniecDev.Frontend.Infrastructure.HttpClients;

/// <summary>
/// Refuses a JSON body over the API's limit before it leaves. The API would close the connection while the
/// website still sends, and the resilience handler would take that for an API that does not answer. A file
/// upload passes, because the import has its own limit.
/// </summary>
internal sealed class JsonBodyLimitDelegatingHandler : DelegatingHandler
{
    private readonly long _maxBodyBytes;

    public JsonBodyLimitDelegatingHandler(long maxBodyBytes)
    {
        _maxBodyBytes = maxBodyBytes;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.Content is JsonContent body)
        {
            // JSON has no length until it is written.
            await body.LoadIntoBufferAsync(cancellationToken);

            if (body.Headers.ContentLength > _maxBodyBytes)
            {
                return new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge) { RequestMessage = request };
            }
        }

        return await base.SendAsync(request, cancellationToken);
    }
}

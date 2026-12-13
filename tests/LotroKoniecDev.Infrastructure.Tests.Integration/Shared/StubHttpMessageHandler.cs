namespace LotroKoniecDev.Infrastructure.Tests.Integration.Shared;

/// <summary>
/// An in-memory <see cref="HttpMessageHandler"/> that returns one prepared response, with no network.
/// </summary>
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly HttpResponseMessage _response;

    public StubHttpMessageHandler(HttpResponseMessage response)
    {
        _response = response;
    }

    public HttpRequestMessage? LastRequest { get; private set; }

    /// <summary>Kept here, because the caller disposes the request's content once it has the answer.</summary>
    public byte[]? LastRequestBody { get; private set; }

    public int RequestCount { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestCount++;
        LastRequest = request;
        LastRequestBody = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        return _response;
    }
}

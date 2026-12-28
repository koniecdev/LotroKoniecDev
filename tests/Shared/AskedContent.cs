using System.Net;
using System.Net.Http.Headers;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// A body that shows whether the server wanted it. Send it with <c>Expect: 100-continue</c>, on a client from
/// <see cref="CreateClient"/>: then the body leaves only after the server asks for it.
/// </summary>
internal sealed class AskedContent : HttpContent
{
    private readonly byte[] _body;

    public bool WasWanted { get; private set; }

    /// <summary>
    /// Waits for the server's go-ahead longer than any answer takes. By default a client gives up after a second
    /// and sends the body.
    /// </summary>
    public static HttpClient CreateClient(Uri baseAddress) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            Expect100ContinueTimeout = TimeSpan.FromMinutes(1)
        })
        {
            BaseAddress = baseAddress
        };

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        WasWanted = true;
        await stream.WriteAsync(_body);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _body.Length;
        return true;
    }

    public AskedContent(byte[] body, string mediaType)
    {
        _body = body;
        Headers.ContentType = new MediaTypeHeaderValue(mediaType);
    }
}

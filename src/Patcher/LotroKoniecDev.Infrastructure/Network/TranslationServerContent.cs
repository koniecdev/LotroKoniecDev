using System.Buffers;
using System.Net;

namespace LotroKoniecDev.Infrastructure.Network;

/// <summary>
/// The body of a translation server answer, read under a limit on silence: a body that keeps coming may
/// take long, and one that stops ends with an <see cref="OperationCanceledException"/> (#1381).
/// A body that cannot be decompressed ends as an <see cref="HttpRequestException"/>, like any other
/// broken answer.
/// </summary>
internal sealed class TranslationServerContent : HttpContent
{
    private const int CopyBufferBytes = 81920;

    private readonly HttpContent _inner;
    private readonly TimeSpan _silenceLimit;
    private readonly TimeProvider _timeProvider;

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(
        Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        using CancellationTokenSource silence = new(_silenceLimit, _timeProvider);
        using CancellationTokenSource limits = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, silence.Token);

        await using Stream body = await _inner.ReadAsStreamAsync(limits.Token);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(CopyBufferBytes);
        try
        {
            while (await ReadAsync(body, buffer, limits.Token) is var read and > 0)
            {
                silence.CancelAfter(_silenceLimit);
                await stream.WriteAsync(buffer.AsMemory(0, read), limits.Token);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    /// <param name="inner">The content of the response. The response still owns and disposes it.</param>
    /// <param name="silenceLimit">The longest wait for the body to open, and for each next part of it.</param>
    public TranslationServerContent(HttpContent inner, TimeSpan silenceLimit, TimeProvider timeProvider)
    {
        _inner = inner;
        _silenceLimit = silenceLimit;
        _timeProvider = timeProvider;

        // BoundedResponseReader refuses a body by its declared length and decodes it by its charset.
        Headers.ContentLength = inner.Headers.ContentLength;
        Headers.ContentType = inner.Headers.ContentType;
    }

    /// <summary>
    /// Damaged gzip throws <see cref="InvalidDataException"/> and damaged brotli a plain
    /// <see cref="InvalidOperationException"/>. A disposed stream is a bug of ours, so it is not called damaged.
    /// </summary>
    private static async ValueTask<int> ReadAsync(Stream body, byte[] buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await body.ReadAsync(buffer, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException and not ObjectDisposedException)
        {
            throw new HttpRequestException("The compressed response body is damaged.", ex);
        }
    }
}

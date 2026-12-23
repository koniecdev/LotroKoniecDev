using System.Net;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Shared;

/// <summary>
/// Sends the requested number of bytes without ever declaring a length, because
/// <see cref="TryComputeLength"/> returns <c>false</c>. That forces the reader down its streaming path,
/// like a chunked response from a server that may lie about the size.
/// </summary>
internal sealed class UndeclaredLengthContent : HttpContent
{
    private readonly long _sizeInBytes;

    public UndeclaredLengthContent(long sizeInBytes)
    {
        _sizeInBytes = sizeInBytes;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        new ZeroStream(_sizeInBytes).CopyToAsync(stream);

    /// <summary>A reader that streams the body gets it without a second copy of the whole body in memory.</summary>
    protected override Task<Stream> CreateContentReadStreamAsync() =>
        Task.FromResult<Stream>(new ZeroStream(_sizeInBytes));

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    private sealed class ZeroStream : ForwardOnlyStream
    {
        private long _remaining;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int take = (int)Math.Min(buffer.Length, _remaining);
            buffer.Span[..take].Clear();
            _remaining -= take;
            return ValueTask.FromResult(take);
        }

        public ZeroStream(long sizeInBytes)
        {
            _remaining = sizeInBytes;
        }
    }
}

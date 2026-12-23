using System.Net;
using System.Threading.Channels;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Shared;

/// <summary>
/// A body that comes one part at a time, when the test hands the part over. A test with its own clock moves
/// it only after <see cref="WaitForReadAsync"/>: the reader has then handled the part before and started
/// its wait for the next one.
/// </summary>
internal sealed class SteppedBodyContent : HttpContent
{
    /// <summary>Real time: it makes a reader that never comes back fail the test instead of hanging it.</summary>
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

    private readonly SteppedStream _body = new();

    public Task WaitForReadAsync() => _body.WaitForReadAsync().WaitAsync(WaitTimeout);

    public void Send(params byte[] part) => _body.Send(part);

    public void End() => _body.Send([]);

    protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(_body);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => _body.CopyToAsync(stream);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    private sealed class SteppedStream : ForwardOnlyStream
    {
        private readonly Channel<byte[]> _parts = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<bool> _reads = Channel.CreateUnbounded<bool>();

        public Task WaitForReadAsync() => _reads.Reader.ReadAsync().AsTask();

        public void Send(byte[] part) => _parts.Writer.TryWrite(part);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _reads.Writer.TryWrite(true);
            byte[] part = await _parts.Reader.ReadAsync(cancellationToken);
            part.CopyTo(buffer);
            return part.Length;
        }
    }
}

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// Refuses a synchronous read, like the body of a request does. It gives a few bytes at a time, so the
/// parser has to read again inside a small record.
/// </summary>
internal sealed class AsyncOnlyStream : MemoryStream
{
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(Span<byte> buffer) => throw new NotSupportedException();

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        byte[] bytes = new byte[Math.Min(buffer.Length, 16)];
        int count = base.Read(bytes, 0, bytes.Length);
        bytes.CopyTo(buffer);

        return ValueTask.FromResult(count);
    }

    public AsyncOnlyStream(byte[] content) : base(content)
    {
    }
}

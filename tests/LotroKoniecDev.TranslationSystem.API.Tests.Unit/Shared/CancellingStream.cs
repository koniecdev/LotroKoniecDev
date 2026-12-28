namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// Cancels at its second read, when the parser is already inside the content.
/// </summary>
internal sealed class CancellingStream : MemoryStream
{
    private readonly CancellationTokenSource _cancellation;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (Position > 0)
        {
            await _cancellation.CancelAsync();
        }

        return await base.ReadAsync(buffer, cancellationToken);
    }

    public CancellingStream(byte[] content, CancellationTokenSource cancellation) : base(content)
    {
        _cancellation = cancellation;
    }
}

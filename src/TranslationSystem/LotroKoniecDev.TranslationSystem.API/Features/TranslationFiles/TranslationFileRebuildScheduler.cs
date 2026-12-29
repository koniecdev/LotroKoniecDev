using System.Threading.Channels;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;

namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// An unbounded channel, so a signal never blocks or fails on a full queue (PERF-04). It lives in the process,
/// which assumes a single API instance; ADR-0021 says what would change that. It holds both kinds of signal,
/// because one worker answers them.
/// </summary>
internal sealed class TranslationFileRebuildScheduler : ITranslationFileRebuildScheduler, IPublicProgressRefreshScheduler
{
    private readonly Channel<string?> _signals = Channel.CreateUnbounded<string?>(
        new UnboundedChannelOptions { SingleReader = true });

    private int _pendingCount;

    /// <summary>
    /// Only the worker may read it. A signal is the language whose file to rebuild, or <c>null</c> when only
    /// the home page numbers changed.
    /// </summary>
    public ChannelReader<string?> Reader => _signals.Reader;

    /// <summary>
    /// Zero means the worker has finished every signal: the rebuilds are done and the count of the home page
    /// numbers after them was tried. The integration tests wait for it before they truncate the tables.
    /// </summary>
    public int PendingCount => Volatile.Read(ref _pendingCount);

    public void Schedule(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        Signal(language);
    }

    public void ScheduleRefresh() => Signal(language: null);

    public void MarkCompleted(int consumedSignalCount) => Interlocked.Add(ref _pendingCount, -consumedSignalCount);

    private void Signal(string? language)
    {
        Interlocked.Increment(ref _pendingCount);
        _signals.Writer.TryWrite(language);
    }
}

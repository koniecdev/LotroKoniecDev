using System.Threading.Channels;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;

namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// An unbounded channel, so a signal never blocks or fails on a full queue (PERF-04). It lives in the process,
/// which assumes a single API instance; ADR-0021 says what would change that. It holds every kind of signal,
/// because one worker answers them.
/// </summary>
internal sealed class TranslationFileRebuildScheduler
    : ITranslationFileRebuildScheduler, IPublicProgressRefreshScheduler, ICatalogProgressRefreshScheduler
{
    private readonly Channel<RebuildWorkerSignal> _signals = Channel.CreateUnbounded<RebuildWorkerSignal>(
        new UnboundedChannelOptions { SingleReader = true });

    private int _pendingCount;

    /// <summary>
    /// Only the worker may read it.
    /// </summary>
    public ChannelReader<RebuildWorkerSignal> Reader => _signals.Reader;

    /// <summary>
    /// Zero means the worker has finished every signal: the rebuilds and the counts after them. A catalog count that
    /// waits for its next try after two failures in a row is not in it. The integration tests wait for zero before
    /// they truncate the tables.
    /// </summary>
    public int PendingCount => Volatile.Read(ref _pendingCount);

    public void Schedule(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);

        Signal(new RebuildWorkerSignal(language, CountsCatalog: true));
    }

    public void ScheduleRefresh() => Signal(new RebuildWorkerSignal(Language: null, CountsCatalog: false));

    public void ScheduleCatalogCount() => Signal(new RebuildWorkerSignal(Language: null, CountsCatalog: true));

    /// <summary>
    /// For the worker, after a failed rebuild. The same round still counts the catalog when a signal asked for it, and
    /// a file that never builds must not repeat the heaviest count every window.
    /// </summary>
    public void ScheduleRebuildAgain(string language) =>
        Signal(new RebuildWorkerSignal(language, CountsCatalog: false));

    public void MarkCompleted(int consumedSignalCount) => Interlocked.Add(ref _pendingCount, -consumedSignalCount);

    private void Signal(RebuildWorkerSignal signal)
    {
        Interlocked.Increment(ref _pendingCount);
        _signals.Writer.TryWrite(signal);
    }
}

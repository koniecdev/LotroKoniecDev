using System.Diagnostics;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using Microsoft.Extensions.Options;

namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// After the first signal it waits one <see cref="TranslationFileRebuildSettings.DebounceWindow"/> and
/// runs one rebuild per language (PERF-04, ADR-0021). The window is fixed, not restarted per signal, so
/// a steady stream of writes can never block the rebuild. It uses the host's token, so a disconnecting
/// client cannot cancel it. The artifact can always be rebuilt, so signals lost at shutdown, and a
/// single-instance design, are accepted. Almost every signal comes from a write that changes the home page
/// numbers, so each round counts them once, while the database is awake (#1954). The progress of the catalog is a
/// heavier count, so it comes last, and only after a write that can change it (#1968).
/// </summary>
internal sealed partial class TranslationFileRebuildWorker : BackgroundService
{
    private readonly TranslationFileRebuildScheduler _scheduler;
    private readonly IPrecomputedTranslationFileProjector _projector;
    private readonly PublicProgressSnapshot _publicProgress;
    private readonly CatalogProgressSnapshot _catalogProgress;
    private readonly TimeProvider _timeProvider;
    private readonly TranslationFileRebuildSettings _settings;
    private readonly ILogger<TranslationFileRebuildWorker> _logger;

    public TranslationFileRebuildWorker(
        TranslationFileRebuildScheduler scheduler,
        IPrecomputedTranslationFileProjector projector,
        PublicProgressSnapshot publicProgress,
        CatalogProgressSnapshot catalogProgress,
        TimeProvider timeProvider,
        IOptions<TranslationFileRebuildSettings> settings,
        ILogger<TranslationFileRebuildWorker> logger)
    {
        _scheduler = scheduler;
        _projector = projector;
        _publicProgress = publicProgress;
        _catalogProgress = catalogProgress;
        _timeProvider = timeProvider;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (await _scheduler.Reader.WaitToReadAsync(stoppingToken))
        {
            if (_settings.DebounceWindow > TimeSpan.Zero)
            {
                await Task.Delay(_settings.DebounceWindow, _timeProvider, stoppingToken);
            }

            int signalCount = 0;
            bool countsCatalog = false;
            Dictionary<string, int> signalCountsByLanguage = new(StringComparer.OrdinalIgnoreCase);
            while (_scheduler.Reader.TryRead(out RebuildWorkerSignal signal))
            {
                signalCount++;
                countsCatalog |= signal.CountsCatalog;
                if (signal.Language is { } language)
                {
                    signalCountsByLanguage[language] = signalCountsByLanguage.GetValueOrDefault(language) + 1;
                }
            }

            try
            {
                foreach ((string language, int languageSignalCount) in signalCountsByLanguage)
                {
                    await RebuildAsync(language, languageSignalCount, stoppingToken);
                }

                // Also after a failed rebuild: the writes behind the signals are committed either way.
                await RefreshPublicProgressAsync(stoppingToken);
                if (countsCatalog)
                {
                    await RefreshCatalogProgressAsync(stoppingToken);
                }
            }
            finally
            {
                _scheduler.MarkCompleted(signalCount);
            }
        }
    }

    private async Task RebuildAsync(string language, int signalCount, CancellationToken stoppingToken)
    {
        try
        {
            await _projector.RebuildAsync(language, stoppingToken);
            LogRebuildCompleted(_logger, language, signalCount);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            // An exception leaving ExecuteAsync stops the host. Scheduling again lets the artifact catch
            // up.
            LogRebuildFailed(_logger, exception, language);
            _scheduler.ScheduleRebuildAgain(language);
        }
    }

    /// <summary>
    /// A failed count repeats no rebuild. It is scheduled again like a failed rebuild, and the last good
    /// numbers stay until one succeeds.
    /// </summary>
    private async Task RefreshPublicProgressAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _publicProgress.RefreshAsync(stoppingToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            LogPublicProgressCountFailed(_logger, exception);
            _scheduler.ScheduleRefresh();
        }
    }

    /// <summary>
    /// A failed count is scheduled again alone, and the last good numbers stay until one succeeds.
    /// </summary>
    private async Task RefreshCatalogProgressAsync(CancellationToken stoppingToken)
    {
        long startedAt = Stopwatch.GetTimestamp();
        try
        {
            int entryCount = (await _catalogProgress.RefreshAsync(stoppingToken)).Count;
            LogCatalogProgressCounted(_logger, entryCount, (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            LogCatalogProgressCountFailed(_logger, exception);
            _scheduler.ScheduleCatalogCount();
        }
    }

    [LoggerMessage(EventId = EventIds.TranslationFileRebuildCompleted, Level = LogLevel.Information, Message = "Precomputed translation file for '{Language}' rebuilt ({SignalCount} coalesced write signal(s))")]
    private static partial void LogRebuildCompleted(ILogger logger, string language, int signalCount);

    [LoggerMessage(EventId = EventIds.TranslationFileRebuildFailed, Level = LogLevel.Error, Message = "Precomputed translation file rebuild for '{Language}' failed; re-scheduled for the next debounce window")]
    private static partial void LogRebuildFailed(ILogger logger, Exception exception, string language);

    [LoggerMessage(EventId = EventIds.PublicProgressCountFailed, Level = LogLevel.Warning, Message = "Could not count the home page numbers; re-scheduled for the next debounce window")]
    private static partial void LogPublicProgressCountFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = EventIds.CatalogProgressCountFailed, Level = LogLevel.Warning, Message = "Could not count the progress of the catalog entries. The progress filter and sort keep the last good numbers; re-scheduled for the next debounce window")]
    private static partial void LogCatalogProgressCountFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = EventIds.CatalogProgressCounted, Level = LogLevel.Information, Message = "Progress of {EntryCount} catalog entries counted in {CountMs} ms")]
    private static partial void LogCatalogProgressCounted(ILogger logger, int entryCount, long countMs);
}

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
    private const double FirstCatalogPauseSeconds = 30;
    private const double LongestCatalogPauseSeconds = 3_600;

    private readonly TranslationFileRebuildScheduler _scheduler;
    private readonly IPrecomputedTranslationFileProjector _projector;
    private readonly PublicProgressSnapshot _publicProgress;
    private readonly CatalogProgressSnapshot _catalogProgress;
    private readonly TimeProvider _timeProvider;
    private readonly TranslationFileRebuildSettings _settings;
    private readonly ILogger<TranslationFileRebuildWorker> _logger;

    private int _catalogFailuresInARow;
    private DateTimeOffset? _catalogRetryAt;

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
        while (await WaitForWorkAsync(stoppingToken))
        {
            if (_settings.DebounceWindow > TimeSpan.Zero)
            {
                await Task.Delay(_settings.DebounceWindow, _timeProvider, stoppingToken);
            }

            int signalCount = 0;
            bool countsCatalog = _catalogRetryAt <= _timeProvider.GetUtcNow();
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

    /// <summary>
    /// Ends with the next signal, or when a catalog count that failed is due again.
    /// </summary>
    private async Task<bool> WaitForWorkAsync(CancellationToken stoppingToken)
    {
        if (_catalogRetryAt is not { } retryAt)
        {
            return await _scheduler.Reader.WaitToReadAsync(stoppingToken);
        }

        TimeSpan untilRetry = retryAt - _timeProvider.GetUtcNow();
        if (untilRetry <= TimeSpan.Zero)
        {
            return true;
        }

        using CancellationTokenSource retryIsDue = new(untilRetry, _timeProvider);
        using CancellationTokenSource either =
            CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, retryIsDue.Token);
        try
        {
            return await _scheduler.Reader.WaitToReadAsync(either.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return true;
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
    /// A failed count is tried again alone, and the last good numbers stay until one succeeds. The first retry comes
    /// with the next round. After that the pause doubles: a count that always runs into the time limit would otherwise
    /// keep a small database busy, and awake, without an end. A write that asks for a count never waits for the pause.
    /// </summary>
    private async Task RefreshCatalogProgressAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _catalogProgress.RefreshAsync(stoppingToken);
            _catalogFailuresInARow = 0;
            _catalogRetryAt = null;
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            _catalogFailuresInARow++;
            if (_catalogFailuresInARow == 1)
            {
                LogCatalogProgressCountFailed(_logger, exception, _catalogFailuresInARow, pauseSeconds: 0);
                _scheduler.ScheduleCatalogCount();
                return;
            }

            double pauseSeconds = Math.Min(
                FirstCatalogPauseSeconds * Math.Pow(2, _catalogFailuresInARow - 2),
                LongestCatalogPauseSeconds);
            LogCatalogProgressCountFailed(_logger, exception, _catalogFailuresInARow, pauseSeconds);
            _catalogRetryAt = _timeProvider.GetUtcNow().AddSeconds(pauseSeconds);
        }
    }

    [LoggerMessage(EventId = EventIds.TranslationFileRebuildCompleted, Level = LogLevel.Information, Message = "Precomputed translation file for '{Language}' rebuilt ({SignalCount} coalesced write signal(s))")]
    private static partial void LogRebuildCompleted(ILogger logger, string language, int signalCount);

    [LoggerMessage(EventId = EventIds.TranslationFileRebuildFailed, Level = LogLevel.Error, Message = "Precomputed translation file rebuild for '{Language}' failed; re-scheduled for the next debounce window")]
    private static partial void LogRebuildFailed(ILogger logger, Exception exception, string language);

    [LoggerMessage(EventId = EventIds.PublicProgressCountFailed, Level = LogLevel.Warning, Message = "Could not count the home page numbers; re-scheduled for the next debounce window")]
    private static partial void LogPublicProgressCountFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = EventIds.CatalogProgressCountFailed, Level = LogLevel.Warning, Message = "Could not count the progress of the catalog entries ({FailuresInARow} failure(s) in a row). The progress filter, the progress sort and the start page use the last good numbers. Before the first good count, each of them counts by itself. The next try comes after {PauseSeconds} s and one debounce window, or with the next write that needs it")]
    private static partial void LogCatalogProgressCountFailed(ILogger logger, Exception exception, int failuresInARow, double pauseSeconds);
}

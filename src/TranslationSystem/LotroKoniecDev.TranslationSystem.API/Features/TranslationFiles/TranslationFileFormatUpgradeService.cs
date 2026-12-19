using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

/// <summary>
/// Schedules a rebuild of every stored translation file at every start (ADR-0047, amendment of
/// 2026-12-19). A new form of the file, such as the <c>#older</c> lines, then reaches players without
/// waiting for the next approve, and so does a rebuild that a shutdown lost. With the same data and code
/// the rebuild writes the same bytes, so the ETag stays the same.
/// </summary>
/// <remarks>
/// Outside the startup path: it must never keep the API from becoming ready, and a database still
/// waking up must end in a log line, not a dead host. The rebuild worker runs the rebuild and schedules a
/// failed one again. With no stored file it schedules nothing: the first approve or import builds it.
/// </remarks>
internal sealed partial class TranslationFileFormatUpgradeService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ITranslationFileRebuildScheduler _scheduler;
    private readonly ILogger<TranslationFileFormatUpgradeService> _logger;

    public TranslationFileFormatUpgradeService(
        IServiceScopeFactory scopeFactory,
        ITranslationFileRebuildScheduler scheduler,
        ILogger<TranslationFileFormatUpgradeService> logger)
    {
        _scopeFactory = scopeFactory;
        _scheduler = scheduler;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await UpgradeAsync(stoppingToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            // An exception leaving ExecuteAsync stops the host, and an old file only means a worse patch.
            // The next approve or import rebuilds it.
            LogStartupRebuildNotScheduled(_logger, exception);
        }
    }

    /// <summary>
    /// Internal so an integration test can run it against real PostgreSQL. The catch above would
    /// otherwise hide a failed read in a log line nobody reads.
    /// </summary>
    internal async Task UpgradeAsync(CancellationToken stoppingToken)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        IApplicationReadDbContext readDbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();

        List<string> languages = await readDbContext.PrecomputedTranslationFiles
            .Select(file => file.Language)
            .ToListAsync(stoppingToken);

        foreach (string language in languages)
        {
            _scheduler.Schedule(language);
            LogStartupRebuildScheduled(_logger, language);
        }
    }

    [LoggerMessage(EventId = EventIds.TranslationFileStartupRebuildScheduled, Level = LogLevel.Information, Message = "Scheduled the start-up rebuild of the stored translation file for '{Language}'")]
    private static partial void LogStartupRebuildScheduled(ILogger logger, string language);

    [LoggerMessage(EventId = EventIds.TranslationFileStartupRebuildNotScheduled, Level = LogLevel.Error, Message = "Could not read the stored translation files at start; the next approve or import will rebuild them")]
    private static partial void LogStartupRebuildNotScheduled(ILogger logger, Exception exception);
}

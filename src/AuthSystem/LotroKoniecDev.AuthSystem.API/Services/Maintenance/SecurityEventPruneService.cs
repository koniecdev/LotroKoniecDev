using Microsoft.EntityFrameworkCore;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;

namespace LotroKoniecDev.AuthSystem.API.Services.Maintenance;

/// <summary>
/// Enforces the trail's retention: a security event is kept for 90 days, the limit the privacy policy
/// names (spec 0015, ADR-0075 §5). It runs once a day, so a row can stay up to a day longer.
/// </summary>
internal sealed partial class SecurityEventPruneService : BackgroundService
{
    internal static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(90);

    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SecurityEventPruneService> _logger;

    public SecurityEventPruneService(
        IServiceScopeFactory serviceScopeFactory,
        TimeProvider timeProvider,
        ILogger<SecurityEventPruneService> logger)
    {
        _serviceScopeFactory = serviceScopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(StartupDelay, _timeProvider, stoppingToken);
        await PruneOnceAsync(stoppingToken);

        using PeriodicTimer timer = new(Interval, _timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await PruneOnceAsync(stoppingToken);
        }
    }

    /// <summary>
    /// Every failure is logged and ignored, because an exception leaving <see cref="ExecuteAsync"/> stops
    /// the host; only a shutdown's cancellation passes through. A delete bypasses the save-time guard,
    /// which refuses any other removal of an event.
    /// </summary>
    internal async Task PruneOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using AsyncServiceScope scope = _serviceScopeFactory.CreateAsyncScope();
            AuthDbContext dbContext = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

            DateTimeOffset threshold = _timeProvider.GetUtcNow() - RetentionPeriod;

            int prunedEvents = await dbContext.SecurityEvents
                .Where(securityEvent => securityEvent.OccurredAt < threshold)
                .ExecuteDeleteAsync(cancellationToken);

            LogPruneCompleted(_logger, prunedEvents, threshold);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogPruneFailed(_logger, exception);
        }
    }

    [LoggerMessage(EventId = EventIds.SecurityEventPruneCompleted, Level = LogLevel.Information, Message = "Security event prune removed {EventCount} event(s) older than {Threshold}")]
    private static partial void LogPruneCompleted(ILogger logger, int eventCount, DateTimeOffset threshold);

    [LoggerMessage(EventId = EventIds.SecurityEventPruneFailed, Level = LogLevel.Error, Message = "Security event prune pass failed. Old events will be retried on the next daily pass.")]
    private static partial void LogPruneFailed(ILogger logger, Exception exception);
}

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.UsageStatistics;

/// <summary>
/// The sessions of the usage statistics (spec 0021): one per run while the switch stays on, closed at the next
/// start, and sent through a queue. The caller calls it only while the player allows the statistics, and the queue asks again before
/// each send, so a switch turned off stops the next one.
/// </summary>
/// <remarks>The desktop app calls it on its UI thread only, so it needs no lock.</remarks>
public sealed partial class UsageSessionTracker
{
    /// <summary>A long offline time must not grow the file without limit.</summary>
    public const int MaxPendingUpdates = 100;

    /// <summary>Sentry refuses an update whose session started longer ago.</summary>
    public static readonly TimeSpan MaxUpdateAge = TimeSpan.FromDays(5);

    private readonly IUsageSessionStore _store;
    private readonly ICommandHandler<SendUsageSessionCommand, Result> _sendHandler;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UsageSessionTracker> _logger;
    private UsageSessionRecord? _record;
    private bool _isLoaded;
    private bool _hasSessionThisRun;
    private bool _isSending;

    /// <summary>Goes up when the player turns the statistics off, so a send on its way writes nothing after it.</summary>
    private int _generation;

    /// <summary>At start, right after the crash marker was taken: the last run's session gets its closing update.</summary>
    /// <param name="crashedAt">When the crash this start took happened, or <c>null</c> when it took none.</param>
    public void CloseLastRun(DateTimeOffset? crashedAt)
    {
        if (Load() is { Current: { } session } record)
        {
            Save(record with { Current = null, Pending = Bound(Close(record, session, crashedAt)) });
        }
    }

    /// <summary>
    /// Starts this run's session and queues its first update. A second call starts nothing, unless the switch was
    /// turned off in between (<see cref="Forget"/>).
    /// </summary>
    public void Begin(string appVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);

        if (_hasSessionThisRun)
        {
            return;
        }

        UsageSessionRecord? loaded = Load();
        IReadOnlyList<UsageSessionUpdate> pending = loaded switch
        {
            // Only a start that skipped CloseLastRun leaves one open, and no marker says it crashed.
            { Current: { } open } => Close(loaded, open, crashedAt: null),
            { } => loaded.Pending,
            _ => []
        };

        // A new id for each app version, so one player is never linked across versions (owner decision 2 on #1675).
        Guid installationId = loaded is not null && loaded.AppVersion == appVersion ? loaded.InstallationId : Guid.NewGuid();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        UsageSessionState session = new(Guid.NewGuid(), now, EndedAt: null, IsInitSent: false);
        UsageSessionUpdate start = new(
            session.SessionId, installationId, Init: true, now, now, UsageSessionStatus.Ok, Errors: 0, appVersion);

        _hasSessionThisRun = true;
        Save(new UsageSessionRecord(appVersion, installationId, session, Bound([.. pending, start])));
    }

    /// <summary>The app's normal end. It only writes the time: Sentry gets nothing from an end with no error.</summary>
    public void EndCleanly()
    {
        if (_hasSessionThisRun && _record is { Current: { EndedAt: null } session } record)
        {
            Save(record with { Current = session with { EndedAt = _timeProvider.GetUtcNow() } });
        }
    }

    /// <summary>The statistics are off: the file goes with the id, the session and the queue.</summary>
    public void Forget()
    {
        _generation++;
        _record = null;
        _isLoaded = true;
        _hasSessionThisRun = false;

        Result deleted = _store.Delete();
        if (deleted.IsFailure)
        {
            LogFileProblem(_logger, deleted.Error.Message);
        }
    }

    /// <summary>
    /// Sends the queue oldest first. It stops at a 429, a 5xx, a network failure, or when <paramref name="isAllowed"/>
    /// says no. A second call while one runs returns at once: the running one sends what was queued meanwhile, also
    /// the first update of a session that started after the switch was turned off and on during a send.
    /// </summary>
    public async Task SendPendingAsync(Func<bool> isAllowed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isAllowed);

        if (_isSending)
        {
            return;
        }

        _isSending = true;
        try
        {
            await SendQueueAsync(isAllowed, cancellationToken);
        }
        finally
        {
            _isSending = false;
        }
    }

    public UsageSessionTracker(
        IUsageSessionStore store,
        ICommandHandler<SendUsageSessionCommand, Result> sendHandler,
        TimeProvider timeProvider,
        ILogger<UsageSessionTracker> logger)
    {
        _store = store;
        _sendHandler = sendHandler;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// The closing update carries <c>Init</c> when the first one never reached Sentry, and replaces it when it still
    /// waits, so the run is counted, and counted twice only when the answer to the first one was lost.
    /// </summary>
    private static List<UsageSessionUpdate> Close(UsageSessionRecord record, UsageSessionState session, DateTimeOffset? crashedAt)
    {
        List<UsageSessionUpdate> pending = record.Pending.Where(update => update.SessionId != session.SessionId).ToList();
        bool countsTheSession = !session.IsInitSent;
        UsageSessionUpdate? closing = (session.EndedAt, crashedAt) switch
        {
            // A clock set back during the run must not put the end before the start: our own check refuses such an update.
            ({ } endedAt, _) when countsTheSession => Closing(UsageSessionStatus.Exited, Latest(endedAt, session.StartedAt), errors: 0),
            ({ }, _) => null,
            // A marker names no session, so a crash from before the next session started is counted here (spec 0021).
            (null, { } at) => Closing(UsageSessionStatus.Crashed, Latest(at, session.StartedAt), errors: 1),
            _ => Closing(UsageSessionStatus.Abnormal, session.StartedAt, errors: 0)
        };

        if (closing is not null)
        {
            pending.Add(closing);
        }

        return pending;

        UsageSessionUpdate Closing(UsageSessionStatus status, DateTimeOffset timestamp, int errors) =>
            new(session.SessionId, record.InstallationId, countsTheSession, session.StartedAt, timestamp, status, errors, record.AppVersion);
    }

    private static DateTimeOffset Latest(DateTimeOffset first, DateTimeOffset second) => first > second ? first : second;

    private static List<UsageSessionUpdate> Bound(IReadOnlyCollection<UsageSessionUpdate> pending) =>
        pending.Skip(Math.Max(0, pending.Count - MaxPendingUpdates)).ToList();

    /// <summary>Worth a later try: the network, Sentry's limit or Sentry's own trouble. Any other refusal would come back the same.</summary>
    private static bool IsWorthRetrying(Error error) =>
        error.Code is DomainErrors.ErrorReport.NetworkErrorCode
            or DomainErrors.ErrorReport.LimitReachedCode
            or DomainErrors.ErrorReport.ServerErrorCode;

    private async Task SendQueueAsync(Func<bool> isAllowed, CancellationToken cancellationToken)
    {
        int generation = _generation;
        while (isAllowed() && WithoutExpired() is { Pending: [{ } next, ..] })
        {
            Result sent = await SendAsync(next, cancellationToken);

            // Turned off during the send: that update's file is gone, and nothing may bring it back. When the switch
            // was turned on again meanwhile, the new file's queue goes next.
            if (generation != _generation)
            {
                generation = _generation;
                continue;
            }

            if (_record is not { } record)
            {
                return;
            }

            if (sent.IsFailure && IsWorthRetrying(sent.Error))
            {
                return;
            }

            Save(Answered(record, next, sent.IsSuccess));
        }
    }

    private async Task<Result> SendAsync(UsageSessionUpdate update, CancellationToken cancellationToken)
    {
        try
        {
            // On the thread pool, as every other network call of the desktop app: finding a proxy can block for seconds.
            return await Task.Run(async () => await _sendHandler.Handle(new SendUsageSessionCommand(update), cancellationToken), cancellationToken);
        }
        catch (Exception ex)
        {
            // A handler answers with a Result, so this is a bug. The update waits for the next start.
            LogSendThrew(_logger, ex);
            return Result.Failure(DomainErrors.ErrorReport.NetworkError(ex.Message));
        }
    }

    /// <param name="wasTaken">
    /// Only a taken first update counts the session. A refusal can come from a proxy or a firewall on the way, so the
    /// closing update then carries <c>Init</c> instead.
    /// </param>
    private static UsageSessionRecord Answered(UsageSessionRecord record, UsageSessionUpdate answered, bool wasTaken)
    {
        List<UsageSessionUpdate> pending = record.Pending.ToList();
        int index = pending.IndexOf(answered);
        if (index >= 0)
        {
            pending.RemoveAt(index);
        }

        UsageSessionState? current = record.Current is { } session && wasTaken && answered.Init && session.SessionId == answered.SessionId
            ? session with { IsInitSent = true }
            : record.Current;
        return record with { Current = current, Pending = pending };
    }

    private UsageSessionRecord? WithoutExpired()
    {
        if (Load() is not { } record)
        {
            return null;
        }

        DateTimeOffset oldestAllowed = _timeProvider.GetUtcNow() - MaxUpdateAge;
        List<UsageSessionUpdate> fresh = record.Pending.Where(update => update.StartedAt >= oldestAllowed).ToList();
        if (fresh.Count == record.Pending.Count)
        {
            return record;
        }

        UsageSessionRecord trimmed = record with { Pending = fresh };
        Save(trimmed);
        return trimmed;
    }

    private UsageSessionRecord? Load()
    {
        if (_isLoaded)
        {
            return _record;
        }

        _isLoaded = true;
        Result<UsageSessionRecord?> read = _store.Read();
        if (read.IsFailure)
        {
            // A file that cannot be used is replaced by the next write.
            LogFileProblem(_logger, read.Error.Message);
            _record = null;
            return null;
        }

        _record = read.Value;
        return _record;
    }

    /// <summary>A failed write keeps the record for this run; the next start reads what the file still holds.</summary>
    private void Save(UsageSessionRecord record)
    {
        _record = record;
        _isLoaded = true;

        Result written = _store.Write(record);
        if (written.IsFailure)
        {
            LogFileProblem(_logger, written.Error.Message);
        }
    }

    [LoggerMessage(
        EventId = EventIds.UsageSessionFileProblem,
        Level = LogLevel.Warning,
        Message = "The usage statistics file could not be used: {Error}")]
    private static partial void LogFileProblem(ILogger logger, string error);

    [LoggerMessage(
        EventId = EventIds.UsageSessionSendThrew,
        Level = LogLevel.Error,
        Message = "Sending a usage session update threw instead of returning a result")]
    private static partial void LogSendThrew(ILogger logger, Exception exception);
}

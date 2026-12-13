using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Monads;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>
/// Leaves a crash for the next start and takes it there (spec 0020). The app has one recorder, made before
/// the DI container, because a container that cannot be built is a crash too.
/// </summary>
public sealed partial class CrashRecorder
{
    private const string CrashStep = "crash";

    private const string CrashedCode = "App.Crashed";

    private readonly ICrashReportStore _store;
    private readonly IDesktopLogReader _logReader;
    private readonly ErrorReportVersions _versions;
    private readonly ILogger _logger;

    /// <summary>The UI thread sets it, and a crash can come from any thread.</summary>
    private volatile bool _isPaused;

    /// <summary>Call it after the log line of the crash, so the report holds that line. The same holds for the other two.</summary>
    public void Record(Exception exception) =>
        Write(() => ErrorReportFailures.From(CrashStep, CrashedCode, exception));

    /// <summary>For an object that is not an exception: only code outside C# can throw one.</summary>
    public void Record(string? thrownObject) =>
        Write(() => new ErrorReportFailure(CrashStep, CrashedCode, thrownObject ?? string.Empty));

    /// <summary>The app ends on it without a throw, and the player sees the same as after a crash.</summary>
    public void RecordMainWindowFailure(Exception exception) =>
        Write(() => ErrorReportFailures.From("open the main window", "App.MainWindowFailed", exception));

    /// <returns>
    /// The crash of an earlier run, or <c>null</c> when there is none, or none to ask about: a file that cannot
    /// be read says nothing, and one that cannot be deleted would make the app ask at every start.
    /// </returns>
    public CrashReport? Take()
    {
        switch (_store.Take())
        {
            case { Deleted: false }:
                LogNotDeleted(_logger);
                return null;
            case { Report: null }:
                LogUnreadable(_logger);
                return null;
            case { } taken:
                return taken.Report;
            default:
                return null;
        }
    }

    /// <summary>
    /// While the app asks about a crash, a new one leaves nothing. A broken report window would otherwise open
    /// at every start, before the main window, and the app could never be used again.
    /// </summary>
    public void Pause() => _isPaused = true;

    public void Resume() => _isPaused = false;

    public CrashRecorder(ICrashReportStore store, IDesktopLogReader logReader, ErrorReportVersions versions, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(logReader);
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(logger);

        _store = store;
        _logReader = logReader;
        _versions = versions;
        _logger = logger;
    }

    /// <remarks>It never throws: the app is ending, and an error here would hide the one that ended it.</remarks>
    private void Write(Func<ErrorReportFailure> describe)
    {
        if (_isPaused)
        {
            return;
        }

        try
        {
            Result written = _store.Write(new CrashReport(describe(), DateTimeOffset.UtcNow, _versions, _logReader.ReadLength()));
            if (written.IsFailure)
            {
                LogNotWritten(_logger, written.Error.Message);
            }
        }
        catch (Exception ex)
        {
            LogRecordFailed(_logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The crash could not be saved for the next start: {Error}")]
    private static partial void LogNotWritten(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The crash could not be saved for the next start")]
    private static partial void LogRecordFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The file of the last crash could not be deleted, so the app does not ask about it")]
    private static partial void LogNotDeleted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The file of the last crash could not be read, so the app does not ask about it")]
    private static partial void LogUnreadable(ILogger logger);
}

using System.Runtime.CompilerServices;
using Avalonia.Threading;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Writes every exception that no code of the app caught to its log, so a player's bug report holds it
/// (#1672). It only writes: it never marks an exception handled or observed, so the app ends in the same
/// cases as without it. One exception can pass more than one handler, and it still gets one line. One that
/// ends the app is also kept for the question at the next start (spec 0020).
/// </summary>
public sealed partial class UnhandledExceptionLog : IDisposable
{
    private static readonly object LoggedMark = new();

    private readonly ConditionalWeakTable<Exception, object> _logged = new();
    private readonly ILogger _logger;
    private readonly CrashRecorder _crashRecorder;
    private readonly Action _flush;
    private readonly Dispatcher _dispatcher;

    /// <summary>The catch around the whole run of the app reports here.</summary>
    public void ReportFatal(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (MarkLogged(exception))
        {
            LogTerminated(_logger, exception);
        }

        // Outside the check: the dispatcher has already written the exception of the UI thread.
        _crashRecorder.Record(exception);
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        _dispatcher.UnhandledExceptionFilter -= OnDispatcherException;
    }

    /// <summary>.NET ends the process right after this event, so the log is flushed here.</summary>
    internal void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is not Exception exception)
        {
            string? thrownObject = e.ExceptionObject.ToString();
            LogTerminatedWithoutException(_logger, thrownObject);
            _crashRecorder.Record(thrownObject);
        }
        else
        {
            if (MarkLogged(exception))
            {
                LogTerminated(_logger, exception);
            }

            _crashRecorder.Record(exception);
        }

        _flush();
    }

    /// <summary>
    /// Avalonia keeps a task for every posted job, so a job that threw also leaves a faulted task. Its
    /// exceptions were already written when the job threw, and they are not written again.
    /// </summary>
    internal void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        IReadOnlyCollection<Exception> inners = e.Exception.Flatten().InnerExceptions;
        bool anyNew = inners.Count == 0;
        foreach (Exception inner in inners)
        {
            anyNew |= MarkLogged(inner);
        }

        if (anyNew)
        {
            LogUnobservedTask(_logger, e.Exception);
        }
    }

    /// <summary>
    /// The filter runs before the dispatcher decides whether to catch, and this handler never changes
    /// that decision. With no <c>UnhandledException</c> handler, the dispatcher throws the exception on.
    /// </summary>
    internal void OnDispatcherException(object? sender, DispatcherUnhandledExceptionFilterEventArgs e)
    {
        if (MarkLogged(e.Exception))
        {
            LogUiThreadException(_logger, e.Exception);
        }
    }

    /// <summary>Attach it right after the logger exists and before Avalonia starts.</summary>
    /// <param name="crashRecorder">Keeps an exception that ends the app for the question at the next start (spec 0020).</param>
    /// <param name="flush">Writes out whatever the logger still holds, before the process ends.</param>
    /// <param name="dispatcher">The UI thread's dispatcher.</param>
    public static UnhandledExceptionLog Attach(ILogger logger, CrashRecorder crashRecorder, Action flush, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(crashRecorder);
        ArgumentNullException.ThrowIfNull(flush);
        ArgumentNullException.ThrowIfNull(dispatcher);

        UnhandledExceptionLog log = new(logger, crashRecorder, flush, dispatcher);
        AppDomain.CurrentDomain.UnhandledException += log.OnUnhandledException;
        TaskScheduler.UnobservedTaskException += log.OnUnobservedTaskException;
        dispatcher.UnhandledExceptionFilter += log.OnDispatcherException;
        return log;
    }

    private UnhandledExceptionLog(ILogger logger, CrashRecorder crashRecorder, Action flush, Dispatcher dispatcher)
    {
        _logger = logger;
        _crashRecorder = crashRecorder;
        _flush = flush;
        _dispatcher = dispatcher;
    }

    private bool MarkLogged(Exception exception) => _logged.TryAdd(exception, LoggedMark);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The desktop app terminated unexpectedly")]
    private static partial void LogTerminated(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The desktop app terminated unexpectedly on a thrown object that is not an exception: {ThrownObject}")]
    private static partial void LogTerminatedWithoutException(ILogger logger, string? thrownObject);

    [LoggerMessage(Level = LogLevel.Critical, Message = "An exception on the desktop app's UI thread reached no handler")]
    private static partial void LogUiThreadException(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A task of the desktop app failed, and nothing read its exception")]
    private static partial void LogUnobservedTask(ILogger logger, Exception exception);
}

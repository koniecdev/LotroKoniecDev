using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// For a task that nothing awaits, such as one a button starts (#1672). Its fault is written to the log
/// when it happens. Without this, .NET reports it only when the garbage collector finds the task, and
/// never when the app ends first. A cancelled task is written too: the one cancel in the app, a stopped
/// download (#1381), never leaves its run, and .NET never reports a cancelled task at all.
/// </summary>
internal static partial class DroppedTask
{
    public static void Forget(this Task task, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(logger);

        // Reading the fault into a logger that writes nothing would hide it from the process-wide task event.
        if (!logger.IsEnabled(LogLevel.Error))
        {
            return;
        }

        _ = task.ContinueWith(
            static (finished, state) => LogEnded((ILogger)state!, finished),
            logger,
            CancellationToken.None,
            TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void LogEnded(ILogger logger, Task finished)
    {
        if (finished.Exception is { } exception)
        {
            LogFaulted(logger, exception.InnerExceptions is [Exception single] ? single : exception);
            return;
        }

        // A cancelled task keeps the exception that ended it, and waiting on it throws that again.
        try
        {
            finished.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException cancellation)
        {
            LogCancelled(logger, cancellation);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A task of the desktop app that nothing waited for failed")]
    private static partial void LogFaulted(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "A task of the desktop app that nothing waited for was cancelled")]
    private static partial void LogCancelled(ILogger logger, Exception exception);
}

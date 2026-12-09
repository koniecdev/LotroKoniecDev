using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// For a task that nothing awaits, such as one a button starts (#1672). Its fault is written to the log
/// when it happens. Without this, .NET reports it only when the garbage collector finds the task, and
/// never when the app ends first.
/// </summary>
internal static partial class DroppedTask
{
    public static void Forget(this Task task, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(logger);

        _ = task.ContinueWith(
            static (finished, state) => LogFaulted((ILogger)state!, Unwrapped(finished.Exception!)),
            logger,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static Exception Unwrapped(AggregateException exception) =>
        exception.InnerExceptions is [Exception single] ? single : exception;

    [LoggerMessage(Level = LogLevel.Error, Message = "A task of the desktop app that nothing waited for failed")]
    private static partial void LogFaulted(ILogger logger, Exception exception);
}

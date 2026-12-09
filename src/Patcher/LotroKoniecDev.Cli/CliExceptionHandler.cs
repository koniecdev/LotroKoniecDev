using LotroKoniecDev.Cli.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LotroKoniecDev.Cli;

/// <summary>
/// The CLI's handler for every exception that no code caught (#1672). A crash leaves a line with its
/// stack trace in <c>patcher.log</c> and exits with <see cref="ExitCodes.OperationFailed"/>. A refused
/// command line keeps Spectre's own text and <see cref="ExitCodes.InvalidArguments"/>. It only writes and
/// picks the exit code: it keeps nothing running.
/// </summary>
internal sealed partial class CliExceptionHandler : IDisposable
{
    private readonly ILogger _logger;
    private readonly IAnsiConsole _console;
    private readonly Action _flush;
    private readonly Func<bool> _isCancellationRequested;

    /// <summary>
    /// Spectre calls it for every exception of a run: parsing, binding, building or running a command.
    /// Spectre then writes nothing itself.
    /// </summary>
    public int Handle(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        switch (exception)
        {
            case CommandAppException { InnerException: ServiceResolutionException }:
            case CommandConfigurationException:
                return Crash(exception);
            case CommandAppException refused:
                WriteAsSpectreDoes(refused);
                LogRefusedCommandLine(_logger, refused);
                return ExitCodes.InvalidArguments;
            case OperationCanceledException when _isCancellationRequested():
                LogCancelled(_logger);
                return ExitCodes.OperationCancelled;
            default:
                return Crash(exception);
        }
    }

    /// <summary>The catch around the whole run of the CLI reports here.</summary>
    public void ReportFatal(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        LogTerminated(_logger, exception);
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
    }

    /// <summary>
    /// .NET ends the process right after this event, so the log is flushed then. A host can also raise it
    /// for an exception the process survives, and then the log stays open for the rest of the run.
    /// </summary>
    internal void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        switch (e.ExceptionObject)
        {
            case Exception exception when e.IsTerminating:
                LogTerminated(_logger, exception);
                break;
            case Exception exception:
                LogSurvived(_logger, exception);
                break;
            default:
                LogUnhandledObject(_logger, e.IsTerminating, e.ExceptionObject.ToString());
                break;
        }

        if (e.IsTerminating)
        {
            _flush();
        }
    }

    internal void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        LogUnobservedTask(_logger, e.Exception);

    /// <summary>Attach it right after the logger exists.</summary>
    /// <param name="flush">Writes out whatever the logger still holds, before the process ends.</param>
    /// <param name="isCancellationRequested">Whether the user pressed Ctrl+C: any other cancellation is a crash.</param>
    public static CliExceptionHandler Attach(
        ILogger logger,
        IAnsiConsole console,
        Action flush,
        Func<bool> isCancellationRequested)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(flush);
        ArgumentNullException.ThrowIfNull(isCancellationRequested);

        CliExceptionHandler handler = new(logger, console, flush, isCancellationRequested);
        AppDomain.CurrentDomain.UnhandledException += handler.OnUnhandledException;
        TaskScheduler.UnobservedTaskException += handler.OnUnobservedTaskException;
        return handler;
    }

    private CliExceptionHandler(
        ILogger logger,
        IAnsiConsole console,
        Action flush,
        Func<bool> isCancellationRequested)
    {
        _logger = logger;
        _console = console;
        _flush = flush;
        _isCancellationRequested = isCancellationRequested;
    }

    /// <summary>The console sink prints the line too, so the player sees the error once, with its stack trace.</summary>
    private int Crash(Exception exception)
    {
        LogUnexpected(_logger, exception);
        return ExitCodes.OperationFailed;
    }

    /// <summary>
    /// The text Spectre writes when no handler is set, so a refused command line reads as before. It copies
    /// Spectre's own rule whole: Spectre 0.57.2 never wraps an exception with pretty text, so the last
    /// branch does not run today.
    /// </summary>
    private void WriteAsSpectreDoes(CommandAppException exception)
    {
        if (exception.Pretty is { } pretty)
        {
            _console.Write(pretty);
            return;
        }

        _console.MarkupLine($"[red]Error:[/] {Markup.Escape(exception.Message)}");
        if (exception.InnerException is CommandAppException { Pretty: { } innerPretty })
        {
            _console.Write(innerPretty);
        }
    }

    /// <summary>Debug keeps it out of the console, which already shows Spectre's text, and in the file.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "The CLI refused its command line")]
    private static partial void LogRefusedCommandLine(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The CLI run was cancelled by the user")]
    private static partial void LogCancelled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The CLI stopped on an exception that no code expected")]
    private static partial void LogUnexpected(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The CLI terminated unexpectedly")]
    private static partial void LogTerminated(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "An exception reached no handler of the CLI, and the CLI goes on")]
    private static partial void LogSurvived(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Critical, Message = "A thrown object that is not an exception reached no handler of the CLI (the CLI ends: {IsTerminating}): {ThrownObject}")]
    private static partial void LogUnhandledObject(ILogger logger, bool isTerminating, string? thrownObject);

    [LoggerMessage(Level = LogLevel.Error, Message = "A task of the CLI failed, and nothing read its exception")]
    private static partial void LogUnobservedTask(ILogger logger, Exception exception);
}

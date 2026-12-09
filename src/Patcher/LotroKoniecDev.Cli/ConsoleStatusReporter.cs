using Microsoft.Extensions.Logging;
using static LotroKoniecDev.Cli.ConsoleWriter;

namespace LotroKoniecDev.Cli;

internal sealed partial class ConsoleStatusReporter : IOperationStatusReporter
{
    private readonly ILogger<ConsoleStatusReporter> _logger;

    public void Report(string message) => WriteInfo(message);

    /// <summary>The console sink prints the line, so the console shows the error once and patcher.log keeps it (#1672).</summary>
    public void ReportUnexpected(Exception exception) => LogUnexpected(_logger, exception);

    public ConsoleStatusReporter(ILogger<ConsoleStatusReporter> logger)
    {
        _logger = logger;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The command stopped on an exception that no code expected")]
    private static partial void LogUnexpected(ILogger logger, Exception exception);
}

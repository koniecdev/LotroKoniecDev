using LotroKoniecDev.Cli;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>An exception a CLI command caught but did not expect reaches patcher.log (#1672).</summary>
public sealed class ConsoleStatusReporterTests
{
    [Fact]
    public void ReportUnexpected_AnException_WritesAnErrorLineWithIt()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        ConsoleStatusReporter reporter = new(new Logger<ConsoleStatusReporter>(loggerFactory));
        InvalidOperationException bug = new("a bug in a command");

        // Act
        reporter.ReportUnexpected(bug);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }
}

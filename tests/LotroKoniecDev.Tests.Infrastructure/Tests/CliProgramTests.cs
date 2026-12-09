using System.Globalization;
using LotroKoniecDev.Cli;
using LotroKoniecDev.Tests.Infrastructure.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The CLI app as <c>Main</c> builds it, with the real services and one stand-in command added (#1672).
/// It proves Spectre gets the handler's exit code, never its own -1.
/// </summary>
public sealed class CliProgramTests : IDisposable
{
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly StringWriter _output = new(CultureInfo.InvariantCulture);
    private readonly CliExceptionHandler _handler;

    [Fact]
    public void CreateApp_ACommandThrows_ExitsWithOperationFailed()
    {
        // Arrange
        ServiceCollection services = Program.CreateServices();
        services.AddSingleton(new CommandFault(new InvalidOperationException("a bug in a command")));
        CommandApp app = Program.CreateApp(services, _handler);
        app.Configure(config =>
        {
            config.ConfigureConsole(PlainConsole());
            config.AddCommand<ThrowingCommand>("throw");
        });

        // Act
        int exitCode = app.Run(["throw"]);

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public void CreateApp_ACommandThrows_WritesTheCommandsOwnException()
    {
        // Arrange: a graph that refuses to build exits with 3 too, but logs the container's exception.
        InvalidOperationException bug = new("a bug in a command");
        ServiceCollection services = Program.CreateServices();
        services.AddSingleton(new CommandFault(bug));
        CommandApp app = Program.CreateApp(services, _handler);
        app.Configure(config =>
        {
            config.ConfigureConsole(PlainConsole());
            config.AddCommand<ThrowingCommand>("throw");
        });

        // Act
        app.Run(["throw"]);

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void CreateApp_AnUnknownCommand_ExitsWithInvalidArguments()
    {
        // Arrange
        CommandApp app = Program.CreateApp(Program.CreateServices(), _handler);
        app.Configure(config => config.ConfigureConsole(PlainConsole()));

        // Act
        int exitCode = app.Run(["unknown"]);

        // Assert
        exitCode.ShouldBe(ExitCodes.InvalidArguments);
    }

    public void Dispose()
    {
        _handler.Dispose();
        _output.Dispose();
        _loggerFactory.Dispose();
    }

    public CliProgramTests()
    {
        _handler = CliExceptionHandler.Attach(_loggerFactory.CreateLogger("test"), PlainConsole(), () => { }, () => false);
    }

    private IAnsiConsole PlainConsole() =>
        AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output),
        });
}

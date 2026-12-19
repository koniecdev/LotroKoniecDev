using System.Globalization;
using LotroKoniecDev.Cli;
using LotroKoniecDev.Infrastructure.GameSearch;
using LotroKoniecDev.Infrastructure.Windows.DatFile;
using LotroKoniecDev.Tests.Infrastructure.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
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

    [Fact]
    public void IsShownOnConsole_TheGameSearchsLines_ShowsOnlyItsWarnings()
    {
        // Arrange: the console already prints the search's progress, so its place-by-place lines stay in the file (#1682).
        List<LogEvent> shown = [];
        using Logger console = ConsoleLogger(shown);
        using SerilogLoggerFactory loggerFactory = new(console);
        DatFileLocator locator = new(NowherePlaces(), loggerFactory.CreateLogger<DatFileLocator>());

        // Act
        locator.LocateAll();

        // Assert
        LogEvent warning = shown.ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogEventLevel.Warning);
        warning.RenderMessage(CultureInfo.InvariantCulture).ShouldContain("refused the Steam folder");
    }

    [Fact]
    public void IsShownOnConsole_ALineFromAnotherPart_IsShown()
    {
        // Arrange
        List<LogEvent> shown = [];
        using Logger console = ConsoleLogger(shown);

        // Act
        console.ForContext<CliExceptionHandler>().Information("Exported 1000 texts");

        // Assert
        shown.ShouldHaveSingleItem().Level.ShouldBe(LogEventLevel.Information);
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

    private static Logger ConsoleLogger(List<LogEvent> shown) =>
        new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Filter.ByIncludingOnly(Program.IsShownOnConsole)
            .WriteTo.Sink(new CollectingSink(shown))
            .CreateLogger();

    /// <summary>No game anywhere, and a Steam folder from the registry that is not a full path, so the search warns once.</summary>
    private static GameSearchPlaces NowherePlaces()
    {
        string nowhere = Path.Combine(Path.GetTempPath(), $"lotro-cli-console-tests-{Guid.NewGuid():N}");
        return new GameSearchPlaces(
            Path.Combine(nowhere, "ssg", "client_local_English.dat"),
            Path.Combine(nowhere, "steam"),
            Path.Combine(nowhere, "data", "client_local_English.dat"),
            (hive, _, _) => hive is RegistryHive.CurrentUser ? "Steam" : null,
            () => [new SearchDrive(Path.GetPathRoot(nowhere)!, DriveType.Fixed, () => true, nowhere)],
            _ => new GameFileWalkResult([], 0, 0, 0, 0, []));
    }

    private IAnsiConsole PlainConsole() =>
        AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_output),
        });

    private sealed class CollectingSink : ILogEventSink
    {
        private readonly List<LogEvent> _events;

        public void Emit(LogEvent logEvent) => _events.Add(logEvent);

        public CollectingSink(List<LogEvent> events)
        {
            _events = events;
        }
    }
}

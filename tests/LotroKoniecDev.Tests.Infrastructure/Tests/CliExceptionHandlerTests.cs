using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using LotroKoniecDev.Cli;
using LotroKoniecDev.Cli.DependencyInjection;
using LotroKoniecDev.Tests.Infrastructure.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The CLI's handler for exceptions that no code caught (#1672), through a real Spectre app with stand-in
/// commands. A crash exits with 3 and leaves its stack trace in the log, and a refused command line keeps 1
/// and Spectre's own text. The .NET events are process-wide, so each test looks for its own exception.
/// </summary>
public sealed class CliExceptionHandlerTests : IDisposable
{
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly StringWriter _output = new(CultureInfo.InvariantCulture);
    private readonly ServiceCollection _services = new();
    private readonly CliExceptionHandler _handler;
    private int _flushes;
    private bool _cancellationRequested;

    public static TheoryData<string[]> RefusedCommandLines =>
    [
        ["unknown"],
        ["named"],
        ["named", "Bilbo", "--count", "many"],
        ["named", NamedCommand.RefusedName],
    ];

    [Fact]
    public void Handle_ACommandThrows_ExitsWithOperationFailed()
    {
        // Arrange
        _services.AddSingleton(new CommandFault(new InvalidOperationException("a bug in a command")));

        // Act
        int exitCode = Run(config => config.AddCommand<ThrowingCommand>("throw"), "throw");

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public void Handle_ACommandThrows_WritesAnErrorLineWithTheException()
    {
        // Arrange
        InvalidOperationException bug = new("a bug in a command");
        _services.AddSingleton(new CommandFault(bug));

        // Act
        Run(config => config.AddCommand<ThrowingCommand>("throw"), "throw");

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void Handle_BuildingTheCommandThrows_ExitsWithOperationFailed()
    {
        // Arrange: Spectre wraps this crash in the same exception type as a value that does not convert.
        _services.AddSingleton(new CommandFault(new InvalidOperationException("a bug in a constructor")));

        // Act
        int exitCode = Run(config => config.AddCommand<ThrowingConstructorCommand>("build"), "build");

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public void Handle_BuildingTheCommandThrows_WritesAnErrorLineThatCarriesTheConstructorsException()
    {
        // Arrange
        InvalidOperationException bug = new("a bug in a constructor");
        _services.AddSingleton(new CommandFault(bug));

        // Act
        Run(config => config.AddCommand<ThrowingConstructorCommand>("build"), "build");

        // Assert
        CapturingLoggerFactory.LogEntry entry = _loggerFactory.Entries
            .Where(candidate => candidate.Exception?.InnerException is ServiceResolutionException resolution && resolution.InnerException == bug)
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void Handle_TheContainerRefusesToBuild_ExitsWithOperationFailed()
    {
        // Act
        int exitCode = Run(config => config.AddCommand<UnregisteredDependencyCommand>("unregistered"), "unregistered");

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public void Handle_TheCommandModelIsInvalid_ExitsWithOperationFailed()
    {
        // Act: two options with one name are our bug, whatever the user typed.
        int exitCode = Run(config => config.AddCommand<DuplicateOptionCommand>("duplicate"), "duplicate");

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Theory]
    [MemberData(nameof(RefusedCommandLines))]
    public void Handle_ARefusedCommandLine_ExitsWithInvalidArguments(string[] args)
    {
        // Act
        int exitCode = Run(config => config.AddCommand<NamedCommand>("named"), args);

        // Assert
        exitCode.ShouldBe(ExitCodes.InvalidArguments);
    }

    [Theory]
    [MemberData(nameof(RefusedCommandLines))]
    public void Handle_ARefusedCommandLine_WritesOnlyADebugLine(string[] args)
    {
        // Act
        Run(config => config.AddCommand<NamedCommand>("named"), args);

        // Assert: Debug keeps it in the log file and out of the console, which shows Spectre's text.
        _loggerFactory.Entries.Where(entry => entry.Exception is CommandAppException).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Debug);
    }

    [Theory]
    [MemberData(nameof(RefusedCommandLines))]
    public void Handle_ARefusedCommandLine_WritesTheTextSpectreWritesWithoutAHandler(string[] args)
    {
        // Arrange
        using StringWriter spectreOutput = new(CultureInfo.InvariantCulture);
        CommandApp withoutHandler = new(new TypeRegistrar(new ServiceCollection()));
        withoutHandler.Configure(config =>
        {
            config.ConfigureConsole(PlainConsole(spectreOutput));
            config.AddCommand<NamedCommand>("named");
        });
        withoutHandler.Run(args);

        // Act
        Run(config => config.AddCommand<NamedCommand>("named"), args);

        // Assert
        _output.ToString().ShouldBe(spectreOutput.ToString());
    }

    [Fact]
    public void Handle_TheUserPressedCtrlC_ExitsWithOperationCancelled()
    {
        // Arrange
        _cancellationRequested = true;
        _services.AddSingleton(new CommandFault(new OperationCanceledException()));

        // Act
        int exitCode = Run(config => config.AddCommand<ThrowingCommand>("throw"), "throw");

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationCancelled);
    }

    [Fact]
    public void Handle_TheUserPressedCtrlC_WritesAnInformationLine()
    {
        // Arrange
        _cancellationRequested = true;
        _services.AddSingleton(new CommandFault(new OperationCanceledException()));

        // Act
        Run(config => config.AddCommand<ThrowingCommand>("throw"), "throw");

        // Assert: a cancel the user asked for is not a failure (#977).
        _loggerFactory.Entries.Where(entry => entry.Level == LogLevel.Information).ShouldHaveSingleItem();
    }

    [Fact]
    public void Handle_ACancellationTheUserDidNotAskFor_ExitsWithOperationFailed()
    {
        // Arrange: a timeout cancels too, and the user never pressed Ctrl+C.
        _services.AddSingleton(new CommandFault(new TaskCanceledException("a timeout")));

        // Act
        int exitCode = Run(config => config.AddCommand<ThrowingCommand>("throw"), "throw");

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public void ReportFatal_AnExceptionOutOfMain_WritesACriticalLineWithIt()
    {
        // Arrange: Main is async, so its usings detach the handler before .NET reports the exception.
        InvalidOperationException bug = new("a bug while the CLI was put together");

        // Act
        _handler.ReportFatal(bug);

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public void OnUnobservedTaskException_AnyTaskException_LeavesItUnobserved()
    {
        // Arrange
        UnobservedTaskExceptionEventArgs taskEvent = new(new AggregateException(new InvalidOperationException("a bug in a dropped task")));

        // Act
        _handler.OnUnobservedTaskException(null, taskEvent);

        // Assert: the handler only writes; it keeps nothing running that .NET would end.
        taskEvent.Observed.ShouldBeFalse();
    }

    [Fact]
    public void Attach_TheRuntimeRaisesTheUnhandledExceptionEvent_WritesACriticalLineWithTheException()
    {
        // Arrange: .NET raises the event as it would for a thread that crashed, and the test process goes on.
        InvalidOperationException bug = new("a bug on a background thread");

        // Act
        ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent(bug);

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public void Dispose_ThenTheRuntimeRaisesTheUnhandledExceptionEvent_WritesNothing()
    {
        // Arrange
        InvalidOperationException bug = new("a bug after the CLI's log closed");
        _handler.Dispose();

        // Act
        ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent(bug);

        // Assert
        _loggerFactory.Entries.ShouldNotContain(entry => entry.Exception == bug);
    }

    [Fact]
    public void OnUnhandledException_AnExceptionNoCodeCaught_WritesACriticalLineWithTheException()
    {
        // Arrange
        InvalidOperationException bug = new("a bug on a background thread");

        // Act
        _handler.OnUnhandledException(null, new UnhandledExceptionEventArgs(bug, isTerminating: true));

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public void OnUnhandledException_AThrownObjectThatIsNotAnException_WritesACriticalLineThatNamesIt()
    {
        // Act: only code outside C# can throw such an object, so this event is the only place to see it.
        _handler.OnUnhandledException(null, new UnhandledExceptionEventArgs("a thrown string 1672", isTerminating: true));

        // Assert
        _loggerFactory.Entries
            .Where(entry => entry.Message.Contains("a thrown string 1672", StringComparison.Ordinal))
            .ShouldHaveSingleItem()
            .Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public void OnUnhandledException_AnEventTheProcessSurvives_KeepsTheLogOpen()
    {
        // Act: a host can raise the event for an exception it survives, and the log must keep writing.
        _handler.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("a bug"), isTerminating: false));

        // Assert
        _flushes.ShouldBe(0);
    }

    [Fact]
    public void OnUnhandledException_AnEventTheProcessSurvives_WritesAnErrorLineWithTheException()
    {
        // Arrange
        InvalidOperationException bug = new("a bug the process survives");

        // Act
        _handler.OnUnhandledException(null, new UnhandledExceptionEventArgs(bug, isTerminating: false));

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void OnUnhandledException_AnExceptionNoCodeCaught_FlushesTheLogOnce()
    {
        // Act
        _handler.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("a bug"), isTerminating: true));

        // Assert
        _flushes.ShouldBe(1);
    }

    [Fact]
    public void Attach_AFaultedTaskNothingReadIsCollected_WritesAnErrorLineWithItsException()
    {
        // Arrange
        InvalidOperationException bug = new("a bug in a dropped task");

        // Act
        DropFaultedTask(bug);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        // Assert
        CapturingLoggerFactory.LogEntry entry = _loggerFactory.Entries
            .Where(candidate => candidate.Exception is AggregateException aggregate && aggregate.InnerExceptions.Contains(bug))
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void Dispose_ThenAFaultedTaskIsCollected_WritesNothing()
    {
        // Arrange
        InvalidOperationException bug = new("a bug after the CLI's log closed");
        _handler.Dispose();

        // Act
        DropFaultedTask(bug);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        // Assert
        _loggerFactory.Entries
            .Where(entry => entry.Exception is AggregateException aggregate && aggregate.InnerExceptions.Contains(bug))
            .ShouldBeEmpty();
    }

    public void Dispose()
    {
        _handler.Dispose();
        _output.Dispose();
        _loggerFactory.Dispose();
    }

    public CliExceptionHandlerTests()
    {
        _handler = CliExceptionHandler.Attach(
            _loggerFactory.CreateLogger("test"),
            PlainConsole(_output),
            () => _flushes++,
            () => _cancellationRequested);
    }

    private static IAnsiConsole PlainConsole(TextWriter output) =>
        AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
        });

    /// <summary>Its own method, so no local of the test keeps the task alive for the garbage collector.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropFaultedTask(Exception exception) => _ = Task.FromException(exception);

    private int Run(Action<IConfigurator> addCommand, params string[] args)
    {
        CommandApp app = new(new TypeRegistrar(_services));
        app.Configure(config =>
        {
            config.ConfigureConsole(PlainConsole(_output));
            config.SetExceptionHandler((exception, _) => _handler.Handle(exception));
            addCommand(config);
        });
        return app.Run(args);
    }
}

using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Avalonia.Threading;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The app's log of exceptions that no code caught (#1672). Every test attaches inside the headless
/// session, because reading the dispatcher outside it makes the test thread the UI thread. The .NET events
/// are process-wide, so each test looks for its own exception instance, never at a count of all lines.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class UnhandledExceptionLogTests
{
    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task Attach_APostedJobThrows_TheExceptionStillLeavesTheDispatcher()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug in a posted job");

        // Act
        Exception? thrown = await Record.ExceptionAsync(() => _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                Dispatcher.UIThread.Post(() => throw bug);
                Dispatcher.UIThread.RunJobs();
            },
            CancellationToken.None));

        // Assert
        thrown.ShouldBeSameAs(bug);
    }

    [Fact]
    public async Task Attach_APostedJobThrows_WritesOneCriticalLineWithTheException()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug in a posted job");

        // Act
        await Record.ExceptionAsync(() => _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                Dispatcher.UIThread.Post(() => throw bug);
                Dispatcher.UIThread.RunJobs();
            },
            CancellationToken.None));

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public async Task Attach_AFaultedTaskNothingReadIsCollected_WritesAnErrorLineWithItsException()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug in a dropped task");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                DropFaultedTask(bug);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            },
            CancellationToken.None);

        // Assert
        CapturingLoggerFactory.LogEntry entry = loggerFactory.Entries
            .Where(candidate => candidate.Exception is AggregateException aggregate && aggregate.InnerExceptions.Contains(bug))
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task Attach_TheRuntimeRaisesTheUnhandledExceptionEvent_WritesACriticalLineWithTheException()
    {
        // Arrange: .NET raises the event as it would for a thread that crashed, and the test process goes on.
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug on a background thread");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent(bug);
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public async Task Dispose_ThenTheRuntimeRaisesTheUnhandledExceptionEvent_WritesNothing()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug after the app's log closed");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                Attach(loggerFactory).Dispose();
                ExceptionHandling.RaiseAppDomainUnhandledExceptionEvent(bug);
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.ShouldNotContain(entry => entry.Exception == bug);
    }

    [Fact]
    public async Task OnUnhandledException_AnExceptionNoCodeCaught_WritesACriticalLineWithTheException()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug on a background thread");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.OnUnhandledException(null, new UnhandledExceptionEventArgs(bug, isTerminating: true));
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public async Task OnUnhandledException_AThrownObjectThatIsNotAnException_WritesACriticalLineThatNamesIt()
    {
        // Arrange: only code outside C# can throw such an object, so this event is the only place to see it.
        using CapturingLoggerFactory loggerFactory = new();

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.OnUnhandledException(null, new UnhandledExceptionEventArgs("a thrown string 1672", isTerminating: true));
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries
            .Where(entry => entry.Message.Contains("a thrown string 1672", StringComparison.Ordinal))
            .ShouldHaveSingleItem()
            .Level.ShouldBe(LogLevel.Critical);
    }

    [Fact]
    public async Task OnUnhandledException_AnExceptionNoCodeCaught_FlushesTheLogOnce()
    {
        // Arrange
        int flushes = 0;

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = UnhandledExceptionLog.Attach(
                    new CapturingLoggerFactory().CreateLogger("test"),
                    new InMemoryCrashReportStore().Recorder(),
                    () => flushes++,
                    Dispatcher.UIThread);
                log.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("a bug"), isTerminating: true));
            },
            CancellationToken.None);

        // Assert
        flushes.ShouldBe(1);
    }

    [Fact]
    public async Task OnUnhandledException_TheStartCatchAlreadyWroteIt_WritesNoSecondLineButStillFlushes()
    {
        // Arrange: an exception out of the start catch reaches the process-wide event next.
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug that ended the run");
        int flushes = 0;

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = UnhandledExceptionLog.Attach(
                    loggerFactory.CreateLogger("test"),
                    new InMemoryCrashReportStore().Recorder(),
                    () => flushes++,
                    Dispatcher.UIThread);
                log.ReportFatal(bug);
                log.OnUnhandledException(null, new UnhandledExceptionEventArgs(bug, isTerminating: true));
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.Count(entry => entry.Exception == bug).ShouldBe(1);
        flushes.ShouldBe(1);
    }

    [Fact]
    public async Task ReportFatal_TheDispatcherAlreadyWroteIt_WritesNoSecondLine()
    {
        // Arrange: a UI-thread exception goes through the dispatcher first, then out of the run.
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug in a posted job");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                Dispatcher.UIThread.Post(() => throw bug);
                try
                {
                    Dispatcher.UIThread.RunJobs();
                }
                catch (InvalidOperationException ex)
                {
                    log.ReportFatal(ex);
                }
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.Count(entry => entry.Exception == bug).ShouldBe(1);
    }

    [Fact]
    public async Task ReportFatal_TheDispatcherAlreadyWroteIt_StillKeepsTheCrashForTheNextStart()
    {
        // Arrange: a UI-thread exception goes through the dispatcher first. It is the most common crash.
        using CapturingLoggerFactory loggerFactory = new();
        InMemoryCrashReportStore store = new();
        InvalidOperationException bug = new("a bug in a posted job");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory, store);
                Dispatcher.UIThread.Post(() => throw bug);
                try
                {
                    Dispatcher.UIThread.RunJobs();
                }
                catch (InvalidOperationException ex)
                {
                    log.ReportFatal(ex);
                }
            },
            CancellationToken.None);

        // Assert
        CrashReport crash = store.Marker.ShouldNotBeNull();
        crash.Failure.Code.ShouldBe("App.Crashed");
        crash.Failure.Exception.ShouldNotBeNull().Message.ShouldBe("a bug in a posted job");
        crash.Failure.Exception.Frames.ShouldNotBeEmpty();
        crash.Versions.ShouldBe(InMemoryCrashReportStore.Versions);
        crash.LogLength.ShouldBe(1234);
    }

    [Fact]
    public async Task OnUnhandledException_AnExceptionOnABackgroundThread_KeepsTheCrashForTheNextStart()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InMemoryCrashReportStore store = new();

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory, store);
                log.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("a bug"), isTerminating: true));
            },
            CancellationToken.None);

        // Assert
        store.Marker.ShouldNotBeNull().Failure.Message.ShouldBe("a bug");
    }

    [Fact]
    public async Task OnUnhandledException_AThrownObjectThatIsNotAnException_KeepsItsTextForTheNextStart()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InMemoryCrashReportStore store = new();

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory, store);
                log.OnUnhandledException(null, new UnhandledExceptionEventArgs("a thrown string", isTerminating: true));
            },
            CancellationToken.None);

        // Assert
        store.Marker.ShouldNotBeNull().Failure.ShouldBe(new ErrorReportFailure("crash", "App.Crashed", "a thrown string"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACrash_TheLogLengthItKeeps_CoversItsOwnLine(bool fromMain)
    {
        // Arrange: the length is read as the number of lines, so a crash kept before its line would see none.
        using CapturingLoggerFactory loggerFactory = new();
        InMemoryCrashReportStore store = new();
        InvalidOperationException bug = new("a bug");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = UnhandledExceptionLog.Attach(
                    loggerFactory.CreateLogger("test"),
                    store.Recorder(logLength: () => loggerFactory.Entries.Count(entry => entry.Exception == bug)),
                    () => { },
                    Dispatcher.UIThread);
                if (fromMain)
                {
                    log.ReportFatal(bug);
                }
                else
                {
                    log.OnUnhandledException(null, new UnhandledExceptionEventArgs(bug, isTerminating: true));
                }
            },
            CancellationToken.None);

        // Assert
        store.Marker.ShouldNotBeNull().LogLength.ShouldBe(1);
    }

    [Fact]
    public async Task OnUnobservedTaskException_AFaultThatDoesNotEndTheApp_LeavesNoCrash()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InMemoryCrashReportStore store = new();

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory, store);
                log.OnUnobservedTaskException(
                    null, new UnobservedTaskExceptionEventArgs(new AggregateException(new InvalidOperationException("a bug in a dropped task"))));
            },
            CancellationToken.None);

        // Assert
        store.Marker.ShouldBeNull();
    }

    [Fact]
    public async Task OnUnobservedTaskException_EveryExceptionWasAlreadyWritten_WritesNoSecondLine()
    {
        // Arrange: Avalonia faults a task for every posted job that threw, and nothing reads it.
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug in a posted job");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.ReportFatal(bug);
                log.OnUnobservedTaskException(null, new UnobservedTaskExceptionEventArgs(new AggregateException(bug)));
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries
            .Count(entry => entry.Exception == bug || entry.Exception is AggregateException aggregate && aggregate.InnerExceptions.Contains(bug))
            .ShouldBe(1);
    }

    [Fact]
    public async Task OnUnobservedTaskException_OneExceptionIsNew_WritesTheWholeTaskException()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException written = new("a bug already in the log");
        InvalidOperationException fresh = new("a bug nobody wrote yet");
        AggregateException taskException = new(written, fresh);

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.ReportFatal(written);
                log.OnUnobservedTaskException(null, new UnobservedTaskExceptionEventArgs(taskException));
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == taskException).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task OnUnobservedTaskException_ATaskExceptionWithNoInnerException_WritesAnErrorLine()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        AggregateException taskException = new();

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.OnUnobservedTaskException(null, new UnobservedTaskExceptionEventArgs(taskException));
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == taskException).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task ReportFatal_AfterTheTaskEventWroteBothOfItsExceptions_WritesNoSecondLine()
    {
        // Arrange: the task event marks every exception it carries, not only the first new one.
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException first = new("the first bug of a task");
        InvalidOperationException second = new("the second bug of a task");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.OnUnobservedTaskException(null, new UnobservedTaskExceptionEventArgs(new AggregateException(first, second)));
                log.ReportFatal(second);
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.ShouldNotContain(entry => entry.Exception == second);
    }

    [Fact]
    public async Task OnUnobservedTaskException_ATaskExceptionThatNestsAWrittenOne_WritesNoSecondLine()
    {
        // Arrange: a task that awaited other tasks can carry their exceptions one level down.
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug already in the log");
        AggregateException taskException = new(new AggregateException(bug));

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.ReportFatal(bug);
                log.OnUnobservedTaskException(null, new UnobservedTaskExceptionEventArgs(taskException));
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.ShouldNotContain(entry => entry.Exception == taskException);
    }

    [Fact]
    public async Task OnUnobservedTaskException_AnyTaskException_LeavesItUnobserved()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        UnobservedTaskExceptionEventArgs taskEvent = new(new AggregateException(new InvalidOperationException("a bug in a dropped task")));

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                using UnhandledExceptionLog log = Attach(loggerFactory);
                log.OnUnobservedTaskException(null, taskEvent);
            },
            CancellationToken.None);

        // Assert: the log only writes; it keeps nothing running that .NET would end.
        taskEvent.Observed.ShouldBeFalse();
    }

    [Fact]
    public async Task Dispose_ThenAFaultedTaskIsCollected_WritesNothing()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug after the app's log closed");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                Attach(loggerFactory).Dispose();
                DropFaultedTask(bug);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries
            .Where(entry => entry.Exception is AggregateException aggregate && aggregate.InnerExceptions.Contains(bug))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task Dispose_ThenAPostedJobThrows_WritesNothing()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("a bug after the app's log closed");

        // Act
        await Record.ExceptionAsync(() => _fixture.Session.Dispatch(
            () =>
            {
                Attach(loggerFactory).Dispose();
                Dispatcher.UIThread.Post(() => throw bug);
                Dispatcher.UIThread.RunJobs();
            },
            CancellationToken.None));

        // Assert
        loggerFactory.Entries.ShouldNotContain(entry => entry.Exception == bug);
    }

    public UnhandledExceptionLogTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static UnhandledExceptionLog Attach(CapturingLoggerFactory loggerFactory, InMemoryCrashReportStore? store = null) =>
        UnhandledExceptionLog.Attach(
            loggerFactory.CreateLogger("test"), (store ?? new InMemoryCrashReportStore()).Recorder(), () => { }, Dispatcher.UIThread);

    /// <summary>Its own method, so no local of the test keeps the task alive for the garbage collector.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DropFaultedTask(Exception exception) => _ = Task.FromException(exception);
}

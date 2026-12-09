using System.Runtime.CompilerServices;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>A task that nothing awaits writes its fault to the log when it happens (#1672).</summary>
public sealed class DroppedTaskTests
{
    [Fact]
    public void Forget_TheTaskFails_WritesAnErrorLineWithItsException()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        TaskCompletionSource running = new();
        InvalidOperationException bug = new("a bug in a button's work");
        running.Task.Forget(loggerFactory.CreateLogger("test"));

        // Act
        running.SetException(bug);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void Forget_TheTaskFailsWithTwoExceptions_WritesTheTaskExceptionWithBoth()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        TaskCompletionSource running = new();
        InvalidOperationException first = new("the first bug");
        InvalidOperationException second = new("the second bug");
        running.Task.Forget(loggerFactory.CreateLogger("test"));

        // Act
        running.SetException([first, second]);

        // Assert
        AggregateException written = loggerFactory.Entries.ShouldHaveSingleItem().Exception.ShouldBeOfType<AggregateException>();
        written.InnerExceptions.ShouldBe([first, second]);
    }

    [Fact]
    public void Forget_TheTaskSucceeds_WritesNothing()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        TaskCompletionSource running = new();
        running.Task.Forget(loggerFactory.CreateLogger("test"));

        // Act
        running.SetResult();

        // Assert
        loggerFactory.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Forget_AnAsyncMethodLetsACancellationOut_WritesAnErrorLineWithIt()
    {
        // Arrange: a timeout leaves an async method as a cancellation, and its task ends cancelled, not failed.
        using CapturingLoggerFactory loggerFactory = new();
        TaskCanceledException timeout = new("a timeout nobody asked for");
        TaskCompletionSource release = new();
        Task running = CancelledAfter(release.Task, timeout);
        running.Forget(loggerFactory.CreateLogger("test"));

        // Act
        release.SetResult();
        await Should.ThrowAsync<TaskCanceledException>(running);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == timeout).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void Forget_ALoggerThatWritesNothing_LeavesTheFaultToTheTaskEvent()
    {
        // Arrange: with no logging set up, only the process-wide task event can still report the fault.
        InvalidOperationException bug = new("a bug with no logger");
        List<Exception> reported = [];
        EventHandler<UnobservedTaskExceptionEventArgs> report = (_, e) =>
        {
            lock (reported)
            {
                reported.AddRange(e.Exception.InnerExceptions);
            }
        };
        TaskScheduler.UnobservedTaskException += report;
        try
        {
            // Act
            ForgetFaultedTask(bug);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= report;
        }

        // Assert
        reported.ShouldContain(bug);
    }

    private static async Task CancelledAfter(Task release, OperationCanceledException cancellation)
    {
        await release;
        throw cancellation;
    }

    /// <summary>Its own method, so no local of the test keeps the task alive for the garbage collector.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ForgetFaultedTask(Exception exception) =>
        Task.FromException(exception).Forget(NullLogger.Instance);
}

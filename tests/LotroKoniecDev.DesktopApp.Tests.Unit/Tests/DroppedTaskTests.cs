using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Forget_TheTaskEndsWithoutAFault_WritesNothing(bool cancelled)
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        TaskCompletionSource running = new();
        running.Task.Forget(loggerFactory.CreateLogger("test"));

        // Act
        if (cancelled)
        {
            running.SetCanceled();
        }
        else
        {
            running.SetResult();
        }

        // Assert
        loggerFactory.Entries.ShouldBeEmpty();
    }
}

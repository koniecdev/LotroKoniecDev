using System.Reflection;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

public sealed class CrashRecorderTests : IDisposable
{
    private readonly CapturingLoggerFactory _loggerFactory = new();

    /// <summary>The files a start must not ask about, and why.</summary>
    public static TheoryData<string, TakenCrashReport> FilesWithNoQuestion() => new()
    {
        { "it cannot be deleted, so every start would ask", new TakenCrashReport(InMemoryCrashReportStore.Crash(), Deleted: false) },
        { "it cannot be read", new TakenCrashReport(null, Deleted: true) },
        { "it can be neither read nor deleted", new TakenCrashReport(null, Deleted: false) }
    };

    public void Dispose() => _loggerFactory.Dispose();

    [Fact]
    public void Record_WhilePaused_LeavesNothing()
    {
        // Arrange: a report window that breaks must not open again at the next start.
        InMemoryCrashReportStore store = new();
        CrashRecorder sut = store.Recorder();

        // Act
        sut.Pause();
        sut.Record(new InvalidOperationException("the report window broke"));

        // Assert
        store.Marker.ShouldBeNull();
    }

    [Fact]
    public void Record_AfterThePauseEnded_KeepsTheCrash()
    {
        // Arrange
        InMemoryCrashReportStore store = new();
        CrashRecorder sut = store.Recorder();
        sut.Pause();
        sut.Resume();

        // Act
        sut.Record(new InvalidOperationException("a later crash"));

        // Assert
        store.Marker.ShouldNotBeNull().Failure.Message.ShouldBe("a later crash");
    }

    [Fact]
    public void Record_AnExceptionFromAClickHandler_KeepsItsOwnMessageAndNotTheWrappers()
    {
        // Arrange: the UI library calls the handler through reflection.
        InMemoryCrashReportStore store = new();
        InvalidOperationException bug = new("the handler broke");

        // Act
        store.Recorder().Record(new TargetInvocationException(new TargetInvocationException(bug)));

        // Assert
        store.Marker.ShouldNotBeNull().Failure.ShouldSatisfyAllConditions(
            failure => failure.Message.ShouldBe("the handler broke"),
            failure => failure.Exception.ShouldNotBeNull().Type.ShouldBe("System.InvalidOperationException"));
    }

    [Fact]
    public void Record_AThrownObjectWithNoText_KeepsACrashWithAnEmptyMessage()
    {
        // Arrange
        InMemoryCrashReportStore store = new();

        // Act
        store.Recorder().Record((string?)null);

        // Assert
        store.Marker.ShouldNotBeNull().Failure.ShouldBe(new ErrorReportFailure("crash", "App.Crashed", string.Empty));
    }

    [Fact]
    public void Record_AFileThatCannotBeWritten_LogsAWarningWithTheReason()
    {
        // Arrange: a full disk, or an antivirus that holds the old file.
        InMemoryCrashReportStore store = new() { WriteFailure = DomainErrors.ErrorReport.FileSystemError("crash-report.json", "the disk is full") };

        // Act
        store.Recorder(_loggerFactory.CreateLogger("test")).Record(new InvalidOperationException("a bug"));

        // Assert
        _loggerFactory.Entries.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            entry => entry.Level.ShouldBe(LogLevel.Warning),
            entry => entry.Message.ShouldContain("the disk is full"));
    }

    [Fact]
    public void Record_AStoreThatThrows_LogsAWarningAndDoesNotThrow()
    {
        // Arrange: the app is ending, and an error here would hide the one that ended it.
        IOException fault = new("the disk is gone");
        InMemoryCrashReportStore store = new() { WriteFault = fault };

        // Act
        store.Recorder(_loggerFactory.CreateLogger("test")).Record(new InvalidOperationException("a bug"));

        // Assert
        _loggerFactory.Entries.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            entry => entry.Level.ShouldBe(LogLevel.Warning),
            entry => entry.Exception.ShouldBeSameAs(fault));
    }

    [Theory]
    [MemberData(nameof(FilesWithNoQuestion))]
    public void Take_AFileWithNoQuestion_GivesNothingAndLogsAWarning(string reason, TakenCrashReport answer)
    {
        // Arrange
        InMemoryCrashReportStore store = new() { BrokenAnswer = answer };

        // Act
        CrashReport? crash = store.Recorder(_loggerFactory.CreateLogger("test")).Take();

        // Assert
        crash.ShouldBeNull(reason);
        _loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public void Take_NoCrash_GivesNothingAndLogsNothing()
    {
        // Act
        CrashReport? crash = new InMemoryCrashReportStore().Recorder(_loggerFactory.CreateLogger("test")).Take();

        // Assert
        crash.ShouldBeNull();
        _loggerFactory.Entries.ShouldBeEmpty();
    }
}

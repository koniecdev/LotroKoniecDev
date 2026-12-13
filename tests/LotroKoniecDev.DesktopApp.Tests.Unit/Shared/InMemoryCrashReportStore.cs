using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Monads;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary>The crash marker with no disk, and the recorder the app would put over it.</summary>
internal sealed class InMemoryCrashReportStore : ICrashReportStore
{
    public static readonly ErrorReportVersions Versions = new("0.2.0", "10.0.26300.0", "10.0.1");

    /// <summary>What a crash left. A test that starts the app after a crash sets it.</summary>
    public CrashReport? Marker { get; set; }

    /// <summary>What <see cref="Take"/> answers instead of the marker, for a file that cannot be read or deleted.</summary>
    public TakenCrashReport? BrokenAnswer { get; init; }

    /// <summary>What the real store answers for a disk error.</summary>
    public Error? WriteFailure { get; init; }

    public Exception? WriteFault { get; init; }

    public Result Write(CrashReport report)
    {
        if (WriteFault is not null)
        {
            throw WriteFault;
        }

        if (WriteFailure is not null)
        {
            return Result.Failure(WriteFailure);
        }

        Marker = report;
        return Result.Success();
    }

    public TakenCrashReport? Take()
    {
        if (BrokenAnswer is not null)
        {
            return BrokenAnswer;
        }

        CrashReport? taken = Marker;
        Marker = null;
        return taken is null ? null : new TakenCrashReport(taken, Deleted: true);
    }

    /// <param name="logLength">The length of the log when the recorder asks for it.</param>
    public CrashRecorder Recorder(ILogger? logger = null, Func<long>? logLength = null)
    {
        IDesktopLogReader logReader = Substitute.For<IDesktopLogReader>();
        logReader.ReadLength().Returns(_ => logLength?.Invoke() ?? 1234);
        return new CrashRecorder(this, logReader, Versions, logger ?? NullLogger.Instance);
    }

    public static CrashReport Crash(string message = "the last run crashed") =>
        new(
            new ErrorReportFailure("crash", "App.Crashed", message, new ErrorReportException("System.Exception", message, [], [])),
            new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero),
            new ErrorReportVersions("0.1.1", "10.0.26300.0", "10.0.1"),
            LogLength: 1234);
}

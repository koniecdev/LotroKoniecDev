using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>Only Windows refuses to delete a file that another program holds open.</summary>
public sealed class CrashReportStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-crash-in-use-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(FileShare.Read, true)]
    [InlineData(FileShare.None, false)]
    public void Take_AFileAnotherProgramHolds_SaysItIsStillThere(FileShare share, bool canBeRead)
    {
        // Arrange
        CrashReportStore sut = new(_folder);
        sut.Write(new CrashReport(
            new ErrorReportFailure("crash", "App.Crashed", "x"),
            DateTimeOffset.UnixEpoch,
            new ErrorReportVersions("0.2.1", "10.0.26300.0", "10.0.1"),
            LogLength: 1));
        using FileStream held = new(Path.Combine(_folder, CrashReportStore.FileName), FileMode.Open, FileAccess.Read, share);

        // Act
        TakenCrashReport? taken = sut.Take();

        // Assert: the caller asks no question then, or it would ask at every start.
        taken.ShouldNotBeNull().Deleted.ShouldBeFalse();
        (taken.Report is not null).ShouldBe(canBeRead);
    }
}

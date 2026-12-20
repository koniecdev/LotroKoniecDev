using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.AppUpdating;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The update's folder clean-up while an installer still holds its file, and the update record and the installer's
/// old log while another program holds them (spec 0016, #1723). Only Windows refuses to delete an open file, so these
/// cases run here; the rest of the workspace's tests run on any OS in <c>Infrastructure.Tests.Integration</c>
/// (ADR-0033, 2026-11-18 amendment).
/// </summary>
public sealed class AppUpdateWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-update-workspace-tests-{Guid.NewGuid():N}");

    private string DownloadsRoot => Path.Combine(_root, "updates");

    private string LogFolder => Path.Combine(_root, "appdata", "LotroPoPolsku");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void CleanUpOldDownloads_AFolderInUse_StaysAndNothingFails()
    {
        // Arrange: an installer that is still running holds its file open.
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);
        string inUse = sut.CreateDownloadFolder().Value;
        string free = sut.CreateDownloadFolder().Value;
        using FileStream held = new(Path.Combine(inUse, "setup.exe"), FileMode.CreateNew, FileAccess.Write, FileShare.None);

        // Act
        sut.CleanUpOldDownloads();

        // Assert
        Directory.Exists(inUse).ShouldBeTrue();
        Directory.Exists(free).ShouldBeFalse();
    }

    [Fact]
    public void TakeUpdateRecord_ARecordAnotherProgramHolds_IsReadButSaysItStayed()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, DownloadsRoot);
        sut.WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0");
        using FileStream held = new(
            Path.Combine(DownloadsRoot, AppUpdateWorkspace.RecordFileName), FileMode.Open, FileAccess.Read, FileShare.Read);

        // Act
        TakenUpdateRecord? record = sut.TakeUpdateRecord();

        // Assert: a record that stays could act again, so the check never skips on it (spec 0016).
        record.ShouldNotBeNull().Kind.ShouldBe(AppUpdateRecordKind.DownloadFailed);
        record.Deleted.ShouldBeFalse();
    }

    [Fact]
    public void TakeUpdateRecord_ARecordAnotherProgramHoldsWithNoSharing_IsUnreadableAndSaysItStayed()
    {
        // Arrange: an antivirus or a backup program may hold the file for a moment as the app starts.
        AppUpdateWorkspace sut = new(DownloadsRoot, DownloadsRoot);
        sut.WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0");
        using FileStream held = new(
            Path.Combine(DownloadsRoot, AppUpdateWorkspace.RecordFileName), FileMode.Open, FileAccess.Read, FileShare.None);

        // Act
        TakenUpdateRecord? record = sut.TakeUpdateRecord();

        // Assert: an unreadable record never skips the update.
        record.ShouldNotBeNull().Kind.ShouldBe(AppUpdateRecordKind.Unreadable);
        record.Deleted.ShouldBeFalse();
    }

    [Fact]
    public void PrepareInstallerLogPath_AnOldLogAnotherProgramHoldsSharedForWriting_IsEmptied()
    {
        // Arrange: a log viewer holds it open, so it cannot be deleted, but it can be emptied.
        string oldLog = WriteOldLog();
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, TimeProvider.System, TimeSpan.Zero);
        using FileStream held = new(oldLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        // Act
        Result<string> logPath = sut.PrepareInstallerLogPath();

        // Assert
        logPath.Value.ShouldBe(oldLog);
        new FileInfo(oldLog).Length.ShouldBe(0);
    }

    [Fact]
    public void PrepareInstallerLogPath_AnOldLogAnotherProgramHoldsWithNoSharing_IsAFileSystemError()
    {
        // Arrange: Setup could not create its log over it either, and a report must never send it (#1723).
        string oldLog = WriteOldLog();
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, TimeProvider.System, TimeSpan.Zero);
        using FileStream held = new(oldLog, FileMode.Open, FileAccess.Read, FileShare.None);

        // Act
        Result<string> logPath = sut.PrepareInstallerLogPath();

        // Assert
        logPath.Error.Code.ShouldBe(DomainErrors.AppUpdate.FileSystemErrorCode);
    }

    [Fact]
    public async Task PrepareInstallerLogPath_AnOldLogHeldForAMoment_IsDeletedOnALaterTry()
    {
        // Arrange: an antivirus holds a file for a moment, and the installer waits for it the same way.
        string oldLog = WriteOldLog();
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, TimeProvider.System, TimeSpan.FromMilliseconds(200));
        FileStream held = new(oldLog, FileMode.Open, FileAccess.Read, FileShare.None);
        Task release = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            await held.DisposeAsync();
        });

        // Act
        Result<string> logPath = sut.PrepareInstallerLogPath();
        await release;

        // Assert
        logPath.IsSuccess.ShouldBeTrue();
        File.Exists(oldLog).ShouldBeFalse();
    }

    private string WriteOldLog()
    {
        Directory.CreateDirectory(LogFolder);
        string oldLog = Path.Combine(LogFolder, "update-install.log");
        File.WriteAllText(oldLog, "the log of the last attempt\r\n");
        return oldLog;
    }
}

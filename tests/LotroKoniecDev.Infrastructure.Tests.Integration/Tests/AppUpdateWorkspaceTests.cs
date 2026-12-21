using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.AppUpdating;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Time.Testing;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The update's folders and its record against the real filesystem (spec 0016). The folder-in-use and
/// record-in-use cases need Windows, so they live in <c>Tests.Infrastructure</c>.
/// </summary>
public sealed class AppUpdateWorkspaceTests : IDisposable
{
    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(200);

    /// <summary>The pause the app ships with: 10 tries, about five seconds in all (ADR-0081).</summary>
    private static readonly TimeSpan AppRetryPause = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);

    /// <summary>Real time. It only turns a pause that never ends on the fake clock into a failure.</summary>
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-update-workspace-tests-{Guid.NewGuid():N}");

    private string DownloadsRoot => Path.Combine(_root, "updates");

    private string LogFolder => Path.Combine(_root, "appdata", "LotroPoPolsku");

    private string RecordPath => Path.Combine(DownloadsRoot, "update-record.json");

    private string MarkerPath => Path.Combine(DownloadsRoot, "install-unfinished.marker");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void CreateDownloadFolder_Twice_GivesTwoNewEmptyFoldersUnderTheRoot()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        Result<string> first = sut.CreateDownloadFolder();
        Result<string> second = sut.CreateDownloadFolder();

        // Assert
        first.Value.ShouldNotBe(second.Value);
        Path.GetDirectoryName(first.Value).ShouldBe(Path.GetFullPath(DownloadsRoot));
        Directory.EnumerateFileSystemEntries(first.Value).ShouldBeEmpty();
        Directory.Exists(second.Value).ShouldBeTrue();
    }

    [Fact]
    public void CleanUpOldDownloads_EarlierFolders_RemovesEveryOne()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);
        string old = sut.CreateDownloadFolder().Value;
        File.WriteAllText(Path.Combine(old, "LotroPoPolsku-Setup-0.1.0.exe"), "old installer");

        // Act
        sut.CleanUpOldDownloads();

        // Assert
        Directory.Exists(old).ShouldBeFalse();
    }

    [Fact]
    public void DeleteDownloadFolder_AFailedUpdatesFolder_RemovesItWithItsFile()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);
        string folder = sut.CreateDownloadFolder().Value;
        File.WriteAllText(Path.Combine(folder, "LotroPoPolsku-Setup-0.3.0.exe"), "refused installer");

        // Act
        sut.DeleteDownloadFolder(folder);

        // Assert
        Directory.Exists(folder).ShouldBeFalse();
    }

    [Fact]
    public void DeleteDownloadFolder_AFolderThatIsGone_DoesNothing()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);
        string folder = Path.Combine(DownloadsRoot, "gone");

        // Act + Assert: best effort, so nothing throws.
        Should.NotThrow(() => sut.DeleteDownloadFolder(folder));
    }

    [Fact]
    public void CleanUpOldDownloads_NoRootYet_DoesNothing()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        sut.CleanUpOldDownloads();

        // Assert
        Directory.Exists(DownloadsRoot).ShouldBeFalse();
    }

    [Fact]
    public void CreateDownloadFolder_ARootThatCannotBeMade_IsAFileSystemError()
    {
        // Arrange: a file stands where the folder should go.
        string blocker = CreateBlockingFile();
        AppUpdateWorkspace sut = new(Path.Combine(blocker, "updates"), LogFolder);

        // Act
        Result<string> folder = sut.CreateDownloadFolder();

        // Assert
        folder.Error.Code.ShouldBe(DomainErrors.AppUpdate.FileSystemErrorCode);
    }

    [Fact]
    public async Task PrepareInstallerLogPathAsync_AFolderThatCannotBeMade_IsAFileSystemError()
    {
        // Arrange
        string blocker = CreateBlockingFile();
        AppUpdateWorkspace sut = new(DownloadsRoot, Path.Combine(blocker, "LotroPoPolsku"));

        // Act
        Result<string> logPath = await sut.PrepareInstallerLogPathAsync(CancellationToken.None);

        // Assert
        logPath.Error.Code.ShouldBe(DomainErrors.AppUpdate.FileSystemErrorCode);
    }

    [Fact]
    public async Task PrepareInstallerLogPathAsync_NoFolderYet_CreatesItAndReturnsAnAbsolutePath()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        Result<string> logPath = await sut.PrepareInstallerLogPathAsync(CancellationToken.None);

        // Assert: Inno Setup stops when it cannot create its log, so the folder must exist first.
        logPath.Value.ShouldBe(Path.Combine(Path.GetFullPath(LogFolder), "update-install.log"));
        Path.IsPathFullyQualified(logPath.Value).ShouldBeTrue();
        Directory.Exists(LogFolder).ShouldBeTrue();
    }

    [Fact]
    public async Task PrepareInstallerLogPathAsync_TheLogOfAnEarlierAttempt_IsDeleted()
    {
        // Arrange: a Setup that fails before it opens its log would leave it, and a report would send it as this attempt's (#1723).
        Directory.CreateDirectory(LogFolder);
        string oldLog = Path.Combine(LogFolder, "update-install.log");
        File.WriteAllText(oldLog, "the log of the last attempt\r\n");
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        Result<string> logPath = await sut.PrepareInstallerLogPathAsync(CancellationToken.None);

        // Assert
        logPath.Value.ShouldBe(Path.GetFullPath(oldLog));
        File.Exists(oldLog).ShouldBeFalse();
    }

    [Fact]
    public async Task PrepareInstallerLogPathAsync_AFolderWhereTheLogShouldBe_IsAFileSystemError()
    {
        // Arrange: nothing can delete or empty it, and Setup could not create its log there either.
        Directory.CreateDirectory(Path.Combine(LogFolder, "update-install.log"));
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, TimeProvider.System, TimeSpan.Zero);

        // Act
        Result<string> logPath = await sut.PrepareInstallerLogPathAsync(CancellationToken.None);

        // Assert
        logPath.Error.Code.ShouldBe(DomainErrors.AppUpdate.FileSystemErrorCode);
    }

    [Fact]
    public async Task PrepareInstallerLogPathAsync_CancelledWhileItWaitsToTryAgain_ThrowsAndTriesNoMore()
    {
        // Arrange: a folder where the log should be fails the first try on every OS.
        string blocker = Path.Combine(LogFolder, "update-install.log");
        Directory.CreateDirectory(blocker);
        FakeTimeProvider clock = new();
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, clock, RetryPause);
        using CancellationTokenSource cancellation = new();

        // Act
        Task<Result<string>> preparing = sut.PrepareInstallerLogPathAsync(cancellation.Token);
        await cancellation.CancelAsync();
        Directory.Delete(blocker);
        clock.Advance(RetryPause);

        // Assert: with the folder gone, one more try would succeed.
        await Should.ThrowAsync<OperationCanceledException>(async () => await preparing.WaitAsync(WaitLimit));
    }

    [Fact]
    public async Task PrepareInstallerLogPathAsync_ALogThatStaysInTheWay_FailsAfterNinePausesOfHalfASecond()
    {
        // Arrange: a folder where the log should be fails every try on every OS, and the app's own pause runs.
        Directory.CreateDirectory(Path.Combine(LogFolder, "update-install.log"));
        TimerWatchingTimeProvider clock = new();
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, clock);

        // Act
        Task<Result<string>> preparing = sut.PrepareInstallerLogPathAsync(CancellationToken.None);
        await clock.WaitForNextTimerAsync();
        clock.Advance(AppRetryPause - OneMillisecond);
        int wakeUpsBeforeTheFirstPauseEnds = clock.WakeUps;
        clock.Advance(OneMillisecond);
        for (int pause = 2; pause <= 9; pause++)
        {
            await clock.WaitForNextTimerAsync();
            clock.Advance(AppRetryPause);
        }

        Result<string> logPath = await preparing.WaitAsync(WaitLimit);

        // Assert
        wakeUpsBeforeTheFirstPauseEnds.ShouldBe(0);
        clock.WakeUps.ShouldBe(9);
        logPath.Error.Code.ShouldBe(DomainErrors.AppUpdate.FileSystemErrorCode);
    }

    [Fact]
    public async Task CleanUpOldDownloads_TheInstallerLogInTheDownloadsFolder_KeepsTheLog()
    {
        // Arrange: the desktop app keeps the installer's log in the downloads folder itself.
        AppUpdateWorkspace sut = new(DownloadsRoot, DownloadsRoot);
        string old = sut.CreateDownloadFolder().Value;
        string installerLog = (await sut.PrepareInstallerLogPathAsync(CancellationToken.None)).Value;
        File.WriteAllText(installerLog, "the last update's log");

        // Act
        sut.CleanUpOldDownloads();

        // Assert
        Directory.Exists(old).ShouldBeFalse();
        File.Exists(installerLog).ShouldBeTrue();
    }

    [Fact]
    public void TakeUpdateRecord_AWrittenRecord_GivesItsKindVersionAndAgeAndDeletesIt()
    {
        // Arrange
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 8, 3, 0, 0, TimeSpan.Zero));
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, clock);
        sut.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0").IsSuccess.ShouldBeTrue();
        clock.Advance(TimeSpan.FromMinutes(4));

        // Act
        TakenUpdateRecord? record = sut.TakeUpdateRecord();

        // Assert
        record.ShouldBe(new TakenUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(4), Deleted: true));
        File.Exists(RecordPath).ShouldBeFalse();
    }

    [Fact]
    public void TakeUpdateRecord_NoRecord_IsNull()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        TakenUpdateRecord? record = sut.TakeUpdateRecord();

        // Assert
        record.ShouldBeNull();
    }

    [Fact]
    public void TakeUpdateRecord_Twice_GivesTheRecordOnlyOnce()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);
        sut.WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0");
        sut.TakeUpdateRecord();

        // Act
        TakenUpdateRecord? second = sut.TakeUpdateRecord();

        // Assert
        second.ShouldBeNull();
    }

    [Fact]
    public void WriteUpdateRecord_Twice_KeepsOnlyTheLatest()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);
        sut.WriteUpdateRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0");

        // Act
        sut.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.1");

        // Assert
        TakenUpdateRecord record = sut.TakeUpdateRecord().ShouldNotBeNull();
        record.Kind.ShouldBe(AppUpdateRecordKind.InstallStarted);
        record.Version.ShouldBe("0.3.1");
    }

    [Fact]
    public void TakeUpdateRecord_ARecordWrittenAfterTheClockMovedBack_HasANegativeAge()
    {
        // Arrange: the record's time lies ahead of the clock now.
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 8, 3, 0, 0, TimeSpan.Zero));
        AppUpdateWorkspace writer = new(DownloadsRoot, LogFolder, clock);
        writer.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0");
        AppUpdateWorkspace reader = new(DownloadsRoot, LogFolder, new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 2, 0, 0, TimeSpan.Zero)));

        // Act
        TakenUpdateRecord? record = reader.TakeUpdateRecord();

        // Assert
        record.ShouldNotBeNull().Age.ShouldBe(TimeSpan.FromHours(-1));
    }

    [Fact]
    public void TakeUpdateRecord_TheRecordTheReleaseSmokeTestPlants_IsRead()
    {
        // Arrange: the text the workflow writes with PowerShell's ConvertTo-Json, in its key order.
        Directory.CreateDirectory(DownloadsRoot);
        File.WriteAllText(
            RecordPath,
            "{\n  \"kind\": \"InstallStarted\",\n  \"version\": \"9.9.9\",\n  \"writtenAt\": \"2026-12-08T03:00:00.0000000Z\"\n}");
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder, new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 3, 1, 0, TimeSpan.Zero)));

        // Act
        TakenUpdateRecord? record = sut.TakeUpdateRecord();

        // Assert
        record.ShouldBe(new TakenUpdateRecord(AppUpdateRecordKind.InstallStarted, "9.9.9", TimeSpan.FromMinutes(1), Deleted: true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"kind\":\"1\",\"version\":\"0.3.0\",\"writtenAt\":\"2026-12-08T03:00:00Z\"}")]
    [InlineData("{\"kind\":\"Unreadable\",\"version\":\"0.3.0\",\"writtenAt\":\"2026-12-08T03:00:00Z\"}")]
    [InlineData("{\"kind\":\"installstarted\",\"version\":\"0.3.0\",\"writtenAt\":\"2026-12-08T03:00:00Z\"}")]
    [InlineData("{\"kind\":\"InstallStarted\",\"version\":\"\",\"writtenAt\":\"2026-12-08T03:00:00Z\"}")]
    [InlineData("{\"kind\":\"InstallStarted\",\"version\":\"0.3.0\"}")]
    [InlineData("{\"kind\":\"InstallStarted\",\"version\":\"0.3.0\",\"writtenAt\":\"yesterday\"}")]
    public void TakeUpdateRecord_AFileThatIsNoRecord_IsUnreadableAndDeleted(string content)
    {
        // Arrange
        Directory.CreateDirectory(DownloadsRoot);
        File.WriteAllText(RecordPath, content);
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        TakenUpdateRecord? record = sut.TakeUpdateRecord();

        // Assert
        record.ShouldNotBeNull().Kind.ShouldBe(AppUpdateRecordKind.Unreadable);
        record.Deleted.ShouldBeTrue();
        File.Exists(RecordPath).ShouldBeFalse();
    }

    [Fact]
    public void WriteUpdateRecord_TheUnreadableKind_Throws()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act + Assert: only the reader may say a record is unreadable.
        Should.Throw<ArgumentOutOfRangeException>(() => sut.WriteUpdateRecord(AppUpdateRecordKind.Unreadable, "0.3.0"));
    }

    [Fact]
    public void WriteUpdateRecord_AFolderWhereTheRecordGoes_IsAFileSystemError()
    {
        // Arrange
        Directory.CreateDirectory(RecordPath);
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        Result written = sut.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0");

        // Assert
        written.Error.Code.ShouldBe(DomainErrors.AppUpdate.FileSystemErrorCode);
    }

    [Fact]
    public void CleanUpOldDownloads_WithARecord_KeepsTheRecord()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, DownloadsRoot);
        string old = sut.CreateDownloadFolder().Value;
        sut.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0");

        // Act
        sut.CleanUpOldDownloads();

        // Assert: the clean-up runs before the record is read, at every start.
        Directory.Exists(old).ShouldBeFalse();
        File.Exists(RecordPath).ShouldBeTrue();
    }

    [Fact]
    public void DeleteUpdateRecord_AWrittenRecord_RemovesIt()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);
        sut.WriteUpdateRecord(AppUpdateRecordKind.InstallStarted, "0.3.0");

        // Act
        sut.DeleteUpdateRecord();

        // Assert
        File.Exists(RecordPath).ShouldBeFalse();
    }

    [Fact]
    public void DeleteUpdateRecord_NoRecordNorFolder_DoesNothing()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act + Assert
        Should.NotThrow(sut.DeleteUpdateRecord);
    }

    [Fact]
    public void HasUnfinishedInstall_TheInstallersMarker_IsTrue()
    {
        // Arrange: the installer writes the marker into the app's updates folder after a failed install.
        Directory.CreateDirectory(DownloadsRoot);
        File.WriteAllText(MarkerPath, string.Empty);
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        bool unfinished = sut.HasUnfinishedInstall();

        // Assert
        unfinished.ShouldBeTrue();
    }

    [Fact]
    public void HasUnfinishedInstall_NoMarkerNorFolder_IsFalse()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, LogFolder);

        // Act
        bool unfinished = sut.HasUnfinishedInstall();

        // Assert
        unfinished.ShouldBeFalse();
    }

    [Fact]
    public void CleanUpOldDownloads_WithTheInstallersMarker_KeepsIt()
    {
        // Arrange
        AppUpdateWorkspace sut = new(DownloadsRoot, DownloadsRoot);
        string old = sut.CreateDownloadFolder().Value;
        File.WriteAllText(MarkerPath, string.Empty);

        // Act
        sut.CleanUpOldDownloads();

        // Assert: only a successful install deletes the marker, so the start's clean-up must leave it.
        Directory.Exists(old).ShouldBeFalse();
        sut.HasUnfinishedInstall().ShouldBeTrue();
    }

    private string CreateBlockingFile()
    {
        Directory.CreateDirectory(_root);
        string blocker = Path.Combine(_root, "blocker");
        File.WriteAllText(blocker, "a file where a folder should be");
        return blocker;
    }
}

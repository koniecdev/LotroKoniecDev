using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class CheckForAppUpdateQueryHandlerTests
{
    private const string Installed = "0.2.0";

    private readonly IGitHubReleaseClient _releaseClient = Substitute.For<IGitHubReleaseClient>();
    private readonly IAppUpdateWorkspace _workspace = Substitute.For<IAppUpdateWorkspace>();
    private readonly IInstalledCopyCheck _installedCopy = Substitute.For<IInstalledCopyCheck>();
    private readonly CheckForAppUpdateQueryHandler _sut;

    [Fact]
    public async Task Handle_NullQuery_Throws()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => _sut.Handle(null!, CancellationToken.None).AsTask());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.0.0")]
    [InlineData("1.0")]
    [InlineData("not a version")]
    public async Task Handle_DevelopmentBuildOrNoStamp_AsksNothing(string? installed)
    {
        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(new CheckForAppUpdateQuery(installed), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.DevelopmentBuild);
        await _releaseClient.DidNotReceive().ListReleasesAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("0.0.0")]
    [InlineData(Installed)]
    public async Task Handle_AnyBuild_CleansUpOldDownloadsFirst(string installed)
    {
        // Arrange
        ReturnsReleases();

        // Act
        await _sut.Handle(new CheckForAppUpdateQuery(installed), CancellationToken.None);

        // Assert: the clean-up has no return value to show it ran.
        _workspace.Received(1).CleanUpOldDownloads();
    }

    [Fact]
    public async Task Handle_ANewerDesktopRelease_OffersItWithGitHubsReleaseAddresses()
    {
        // Arrange
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
        result.Value.Update.ShouldBe(new AvailableAppUpdate(
            new DesktopVersion(0, 3, 0),
            new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"),
            new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256")));
    }

    [Fact]
    public async Task Handle_SeveralReleases_OffersTheHighestVersionWhateverTheOrder()
    {
        // Arrange: GitHub lists by date, so a later fix of an older line can come first.
        ReturnsReleases(Release("desktop-v0.3.1"), Release("v0.9.0"), Release("desktop-v0.10.0"), Release("desktop-v0.4.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Update.ShouldNotBeNull().Version.ShouldBe(new DesktopVersion(0, 10, 0));
    }

    [Theory]
    [InlineData("desktop-v0.2.0")]
    [InlineData("desktop-v0.1.9")]
    public async Task Handle_NoReleaseNewerThanTheApp_IsUpToDate(string tag)
    {
        // Arrange
        ReturnsReleases(Release(tag));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpToDate);
        result.Value.Update.ShouldBeNull();
    }

    public static TheoryData<GitHubRelease> ReleasesThatAreNeverOffered() =>
    [
        Release("desktop-v9.0.0") with { IsDraft = true },
        Release("desktop-v9.0.0") with { IsPrerelease = true },
        Release("v9.0.0"),
        Release("desktop-v09.0.0"),
        Release("desktop-v9.0.0-rc1"),
        Release("desktop-v9.0.0") with { Assets = [Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe"), Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256.sig")] },
        Release("desktop-v9.0.0") with { Assets = [Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256"), Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256.sig")] },
        Release("desktop-v9.0.0") with
        {
            Assets =
            [
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256")
            ]
        },
        Release("desktop-v9.0.0") with
        {
            Assets =
            [
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256"),
                new GitHubReleaseAsset(
                    "LotroPoPolsku-Setup-9.0.0.exe.sha256.sig",
                    new Uri("https://evil.example.com/LotroPoPolsku-Setup-9.0.0.exe.sha256.sig"))
            ]
        },
        Release("desktop-v9.0.0") with
        {
            Assets =
            [
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.1.exe.sha256.sig")
            ]
        },
        Release("desktop-v9.0.0") with
        {
            Assets =
            [
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.1.exe"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.1.exe.sha256"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256.sig")
            ]
        },
        Release("desktop-v9.0.0") with
        {
            Assets =
            [
                new GitHubReleaseAsset("LotroPoPolsku-Setup-9.0.0.exe", new Uri("https://evil.example.com/LotroPoPolsku-Setup-9.0.0.exe")),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256.sig")
            ]
        },
        Release("desktop-v9.0.0") with
        {
            Assets =
            [
                new GitHubReleaseAsset(
                    "LotroPoPolsku-Setup-9.0.0.exe",
                    new Uri("https://github.com/someone/else/releases/download/desktop-v9.0.0/LotroPoPolsku-Setup-9.0.0.exe")),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256.sig")
            ]
        },
        Release("desktop-v9.0.0") with
        {
            Assets =
            [
                new GitHubReleaseAsset("LotroPoPolsku-Setup-9.0.0.exe", null),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256"),
                Asset("desktop-v9.0.0", "LotroPoPolsku-Setup-9.0.0.exe.sha256.sig")
            ]
        }
    ];

    [Theory]
    [MemberData(nameof(ReleasesThatAreNeverOffered))]
    public async Task Handle_AReleaseOffTheContract_IsNeverOfferedAndTheNextOneIs(GitHubRelease bad)
    {
        // Arrange
        ReturnsReleases(bad, Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Update.ShouldNotBeNull().Version.ShouldBe(new DesktopVersion(0, 3, 0));
    }

    [Fact]
    public async Task Handle_NoDesktopReleaseAmongTheListed_IsAFailedCheckNotUpToDate()
    {
        // Arrange: only server releases and a draft.
        ReturnsReleases(Release("v0.1.0"), Release("desktop-v0.3.0") with { IsDraft = true });

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.CheckFailed);
        result.Value.Failure.ShouldNotBeNull().Code.ShouldBe(DomainErrors.AppUpdate.NoDesktopReleaseCode);
    }

    [Fact]
    public async Task Handle_OnlyReleasesTheMaintainerHasNotSignedYet_IsUpToDateNotAFailure()
    {
        // Arrange: a newer release with its installer and its SHA-256 file, waiting for its signature.
        GitHubRelease unsigned = Release("desktop-v0.3.0");
        ReturnsReleases(unsigned with { Assets = [.. unsigned.Assets.Where(asset => !asset.Name.EndsWith(".sig", StringComparison.Ordinal))] });

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpToDate);
    }

    [Fact]
    public async Task Handle_AnEmptyList_IsAFailedCheck()
    {
        // Arrange
        ReturnsReleases();

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.CheckFailed);
        result.Value.Failure.ShouldNotBeNull().Code.ShouldBe(DomainErrors.AppUpdate.NoDesktopReleaseCode);
    }

    [Theory]
    [InlineData(DomainErrors.AppUpdate.NetworkErrorCode)]
    [InlineData(DomainErrors.AppUpdate.TimedOutCode)]
    [InlineData(DomainErrors.AppUpdate.RateLimitedCode)]
    [InlineData(DomainErrors.AppUpdate.UnexpectedStatusCode)]
    [InlineData(DomainErrors.AppUpdate.HostRefusedCode)]
    [InlineData(DomainErrors.AppUpdate.ResponseTooLargeCode)]
    [InlineData(DomainErrors.AppUpdate.InvalidResponseCode)]
    public async Task Handle_TheListCannotBeRead_IsAFailedCheckWithTheReason(string code)
    {
        // Arrange
        _releaseClient.ListReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result.Failure<IReadOnlyList<GitHubRelease>>(new Domain.Core.BuildingBlocks.Error(code, "reason")));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert: the check never fails the caller, so the app keeps running.
        result.IsSuccess.ShouldBeTrue();
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.CheckFailed);
        result.Value.Failure.ShouldNotBeNull().Code.ShouldBe(code);
    }

    [Fact]
    public async Task Handle_NoUpdateRecord_ChecksAsUsual()
    {
        // Arrange
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_AFailedDownloadRecordThatWasDeleted_SkipsThisStartAndAsksGitHubNothing(bool startedAfterFailedInstall)
    {
        // Arrange
        HasRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0", TimeSpan.FromDays(30));

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, startedAfterFailedInstall), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        result.Value.SkippedAfter.ShouldBe(AppUpdateRecordKind.DownloadFailed);
        await _releaseClient.DidNotReceive().ListReleasesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_AFailedDownloadRecordThatCouldNotBeDeleted_ChecksSoItNeverSkipsTwice()
    {
        // Arrange
        HasRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0", TimeSpan.FromMinutes(1), deleted: false);
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(59)]
    [InlineData(-59)]
    [InlineData(60)]
    [InlineData(-60)]
    public async Task Handle_TheInstallersRestartAfterAFailedInstall_SkipsThisStart(int minutesAgo)
    {
        // Arrange
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(minutesAgo));

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        result.Value.SkippedAfter.ShouldBe(AppUpdateRecordKind.InstallStarted);
        await _releaseClient.DidNotReceive().ListReleasesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_TheInstallersRestartWithARecordThatCouldNotBeDeleted_StillSkipsThisStart()
    {
        // Arrange: another program holds the record. Installing anyway would loop with nobody at the PC;
        // the record's age and the flag keep it from skipping for good.
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(1), deleted: false);

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        await _releaseClient.DidNotReceive().ListReleasesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ThePlayersStartAfterAFailedInstall_TriesAgain()
    {
        // Arrange: no flag, so the player started this copy (owner decision of 2026-12-08 on #1679).
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(1));
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
    }

    [Theory]
    [InlineData(61)]
    [InlineData(-61)]
    [InlineData(60 * 24 * 7)]
    public async Task Handle_TheRestartFlagWithAnOldRecord_TriesAgain(int minutesAgo)
    {
        // Arrange: a flag a shortcut carries meets an old record, which never skips.
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(minutesAgo));
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
    }

    [Fact]
    public async Task Handle_TheRecordNamesTheInstalledVersion_ChecksAndLogsTheUpdate()
    {
        // Arrange: the install worked, and the new version reads the record its old copy wrote.
        HasRecord(AppUpdateRecordKind.InstallStarted, Installed, TimeSpan.FromMinutes(1));
        ReturnsReleases(Release("desktop-v0.3.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        Result<AppUpdateCheckResponse> result = await sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
        logs.Entries.Where(logged => logged.EventId.Id == 5311).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public async Task Handle_AnUnreadableRecordAtAPlayersStart_ChecksAndLogsAWarning()
    {
        // Arrange
        HasRecord(AppUpdateRecordKind.Unreadable, string.Empty, TimeSpan.Zero);
        ReturnsReleases(Release("desktop-v0.3.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        Result<AppUpdateCheckResponse> result = await sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
        logs.Entries.ShouldContain(logged => logged.EventId.Id == 5312 && logged.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Handle_AnUnreadableRecordAtTheInstallersRestart_SkipsThisStart()
    {
        // Arrange: an antivirus holds the record as the installer starts the app after a failed install.
        // Installing again would loop with nobody at the PC.
        HasRecord(AppUpdateRecordKind.Unreadable, string.Empty, TimeSpan.Zero, deleted: false);

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        result.Value.SkippedAfter.ShouldBe(AppUpdateRecordKind.InstallStarted);
        await _releaseClient.DidNotReceive().ListReleasesAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(AppUpdateRecordKind.InstallStarted, "0.3.0", "0.3.0")]
    [InlineData(AppUpdateRecordKind.Unreadable, "", null)]
    [InlineData(AppUpdateRecordKind.InstallStarted, "0.3.0 C:\\Users\\Janek", null)]
    public async Task Handle_TheInstallersRestartAfterAFailedInstall_NamesTheVersionThatFailed(
        AppUpdateRecordKind kind, string recordVersion, string? expectedVersion)
    {
        // Arrange: the report of the failed update names that version (#1723), unless its record holds none.
        HasRecord(kind, recordVersion, TimeSpan.Zero);

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.SkippedVersion.ShouldBe(expectedVersion);
    }

    [Fact]
    public async Task Handle_ARecordThatCouldNotBeDeleted_LogsAWarning()
    {
        // Arrange
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(1), deleted: false);
        ReturnsReleases();
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        await sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None);

        // Assert: the log is the only trace of a record that stays.
        logs.Entries.ShouldContain(logged => logged.EventId.Id == 5312 && logged.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Handle_ADevelopmentBuildRestartedAfterAFailedInstall_StillSkips()
    {
        // Arrange: the release smoke test proves the installer's restart with a developer build.
        HasRecord(AppUpdateRecordKind.InstallStarted, "9.9.9", TimeSpan.FromMinutes(1));

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery("0.0.0", StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
    }

    [Fact]
    public async Task Handle_AnUnfinishedInstallAtTheInstallersRestart_SkipsWithAWarningAndNoUpdatedLine()
    {
        // Arrange: the restore could not put the new exe back, so the restarted app is the version it failed to install.
        InstallerLeftItsMarker();
        HasRecord(AppUpdateRecordKind.InstallStarted, Installed, TimeSpan.FromMinutes(1));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        Result<AppUpdateCheckResponse> result = await sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        logs.Entries.ShouldContain(logged => logged.EventId.Id == 5314 && logged.Level == LogLevel.Warning);
        logs.Entries.ShouldNotContain(logged => logged.EventId.Id == 5311);
    }

    [Fact]
    public async Task Handle_AnUnfinishedInstallAtAPlayersStart_OffersTheInstalledVersionAgain()
    {
        // Arrange
        InstallerLeftItsMarker();
        ReturnsReleases(Release("desktop-v0.2.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        Result<AppUpdateCheckResponse> result = await sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
        result.Value.Update.ShouldNotBeNull().Version.ShouldBe(new DesktopVersion(0, 2, 0));
        logs.Entries.Where(logged => logged.EventId.Id == 5315).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Theory]
    [InlineData(false, 61)]
    [InlineData(true, 61)]
    [InlineData(false, 60 * 24)]
    public async Task Handle_AnUnfinishedInstallWithAnOldRecordForTheInstalledVersion_OffersItAgain(bool startedAfterFailedInstall, int minutesAgo)
    {
        // Arrange: the record is too old to be the start Setup made right after its install.
        InstallerLeftItsMarker();
        HasRecord(AppUpdateRecordKind.InstallStarted, Installed, TimeSpan.FromMinutes(minutesAgo));
        ReturnsReleases(Release("desktop-v0.2.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, startedAfterFailedInstall), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
    }

    [Fact]
    public async Task Handle_AnUnfinishedInstallWithAFailedStartOfAnotherVersion_OffersTheInstalledVersionAgain()
    {
        // Arrange: a player's start after the restored exe failed to install the newer version it names.
        InstallerLeftItsMarker();
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(1));
        ReturnsReleases(Release("desktop-v0.2.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(59)]
    [InlineData(-59)]
    public async Task Handle_AnUnfinishedInstallAtSetupsOwnStartAfterASuccess_WaitsForALaterStart(int minutesAgo)
    {
        // Arrange: Setup could not delete its marker after a success and starts the app with no flag. A repair
        // now would install again with nobody at the PC, every time (owner decision of 2026-12-08 on #1679).
        InstallerLeftItsMarker();
        HasRecord(AppUpdateRecordKind.InstallStarted, Installed, TimeSpan.FromMinutes(minutesAgo));
        ReturnsReleases(Release("desktop-v0.2.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpToDate);
    }

    [Fact]
    public async Task Handle_AnUnfinishedInstallAtSetupsOwnStartAfterASuccess_LogsTheUpdateAndTheWarning()
    {
        // Arrange
        InstallerLeftItsMarker();
        HasRecord(AppUpdateRecordKind.InstallStarted, Installed, TimeSpan.FromMinutes(1));
        ReturnsReleases(Release("desktop-v0.2.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        await sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None);

        // Assert
        logs.Entries.ShouldContain(logged => logged.EventId.Id == 5311 && logged.Level == LogLevel.Information);
        logs.Entries.ShouldContain(logged => logged.EventId.Id == 5314 && logged.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Handle_AnUnfinishedInstallAndANewerRelease_OffersTheNewerOne()
    {
        // Arrange
        InstallerLeftItsMarker();
        ReturnsReleases(Release("desktop-v0.2.0"), Release("desktop-v0.3.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        Result<AppUpdateCheckResponse> result = await sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None);

        // Assert
        result.Value.Update.ShouldNotBeNull().Version.ShouldBe(new DesktopVersion(0, 3, 0));
        logs.Entries.ShouldNotContain(logged => logged.EventId.Id == 5315);
    }

    [Theory]
    [InlineData("desktop-v0.1.0")]
    [InlineData("v0.2.0")]
    public async Task Handle_AnUnfinishedInstallWithNoSignedReleaseOfThatVersion_IsUpToDateWithTheWarning(string tag)
    {
        // Arrange: only an older desktop release, or the server's release of the same number.
        InstallerLeftItsMarker();
        ReturnsReleases(Release(tag), Release("desktop-v0.1.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        Result<AppUpdateCheckResponse> result = await sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpToDate);
        logs.Entries.ShouldContain(logged => logged.EventId.Id == 5314 && logged.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Handle_AnUnfinishedInstallAndAnUnsignedReleaseOfThatVersion_IsUpToDate()
    {
        // Arrange: the maintainer has not signed this version's release (ADR-0080).
        InstallerLeftItsMarker();
        GitHubRelease unsigned = Release("desktop-v0.2.0");
        ReturnsReleases(unsigned with { Assets = [.. unsigned.Assets.Where(asset => !asset.Name.EndsWith(".sig", StringComparison.Ordinal))] });

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpToDate);
    }

    [Fact]
    public async Task Handle_AnUnfinishedInstallAfterAFailedDownload_StillSkipsThisStartOnce()
    {
        // Arrange: the repair's download failed (owner decision of 2026-12-08 on #1679); the marker stays for the next start.
        InstallerLeftItsMarker();
        HasRecord(AppUpdateRecordKind.DownloadFailed, Installed, TimeSpan.FromMinutes(1));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        result.Value.SkippedAfter.ShouldBe(AppUpdateRecordKind.DownloadFailed);
    }

    [Fact]
    public async Task Handle_ADevelopmentBuildWithAnUnfinishedInstallAtTheInstallersRestart_StillSkips()
    {
        // Arrange: the release smoke test proves the partial restore with a developer build and a record for it.
        InstallerLeftItsMarker();
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.0.0", TimeSpan.FromMinutes(1));

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery("0.0.0", StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
    }

    [Fact]
    public async Task Handle_ACopyWhileTheInstallOnRecordHoldsAnotherProgram_AsksNothingAndSaysSo()
    {
        // Arrange
        RunsAs(RunningCopy.AnotherCopy);
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.NotTheInstalledCopy);
        result.Value.Update.ShouldBeNull();
        await _releaseClient.DidNotReceive().ListReleasesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ACopyThatCarriesTheInstallersMarker_DoesNotReinstallItsOwnVersion()
    {
        // Arrange: the marker came with a copy of the installed folder (#1712).
        InstallerLeftItsMarker();
        RunsAs(RunningCopy.AnotherCopy);
        ReturnsReleases(Release("desktop-v0.2.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.NotTheInstalledCopy);
        await _releaseClient.DidNotReceive().ListReleasesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_ACopyWithTheRecordOfItsLastInstall_DoesNotInstallAgain()
    {
        // Arrange: the copy ran Setup at its last start, and Setup updated the installed app instead.
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(1));
        RunsAs(RunningCopy.AnotherCopy);
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.NotTheInstalledCopy);
    }

    [Fact]
    public async Task Handle_ACopyAfterAFailedDownload_SaysItIsACopyInsteadOfThatItTriesAgain()
    {
        // Arrange: the skip's text promises a try at the next start, which a copy never makes.
        HasRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0", TimeSpan.FromMinutes(1));
        RunsAs(RunningCopy.AnotherCopy);

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.NotTheInstalledCopy);
    }

    [Fact]
    public async Task Handle_ACopyStartedWithTheFailedInstallFlag_SaysItIsACopy()
    {
        // Arrange
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(1));
        RunsAs(RunningCopy.AnotherCopy);

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.NotTheInstalledCopy);
    }

    [Theory]
    [InlineData(RunningCopy.NoInstalledApp)]
    [InlineData(RunningCopy.Unknown)]
    public async Task Handle_NoInstallOnRecordOrNoAnswerAfterAFailedDownload_StillSkipsOnce(RunningCopy runningCopy)
    {
        // Arrange
        HasRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0", TimeSpan.FromMinutes(1));
        RunsAs(runningCopy);

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        result.Value.SkippedAfter.ShouldBe(AppUpdateRecordKind.DownloadFailed);
    }

    [Theory]
    [InlineData(RunningCopy.NoInstalledApp)]
    [InlineData(RunningCopy.Unknown)]
    public async Task Handle_NoInstallOnRecordOrNoAnswerAtTheInstallersRestartAfterAFailedInstall_StillSkips(RunningCopy runningCopy)
    {
        // Arrange: without the skip, the installer's own restart would install again with nobody at the PC.
        HasRecord(AppUpdateRecordKind.InstallStarted, "0.3.0", TimeSpan.FromMinutes(1));
        RunsAs(runningCopy);

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(
            new CheckForAppUpdateQuery(Installed, StartedAfterFailedInstall: true), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.Skipped);
        result.Value.SkippedAfter.ShouldBe(AppUpdateRecordKind.InstallStarted);
    }

    [Fact]
    public async Task Handle_ACopyWithARecord_StillTakesTheRecord()
    {
        // Arrange: the record acts once, whoever reads it.
        HasRecord(AppUpdateRecordKind.DownloadFailed, "0.3.0", TimeSpan.FromMinutes(1));
        RunsAs(RunningCopy.AnotherCopy);

        // Act
        await Check();

        // Assert: taking the record deletes it, which the answer does not show.
        _workspace.Received(1).TakeUpdateRecord();
    }

    [Theory]
    [InlineData(RunningCopy.ThisCopy)]
    [InlineData(RunningCopy.NoInstalledApp)]
    [InlineData(RunningCopy.Unknown)]
    public async Task Handle_TheInstalledAppNoInstallOnRecordOrNoAnswer_StillOffersTheUpdate(RunningCopy runningCopy)
    {
        // Arrange: with no install on record the installer makes one (owner decision of 2026-12-21 on #1712).
        RunsAs(runningCopy);
        ReturnsReleases(Release("desktop-v0.3.0"));

        // Act
        Result<AppUpdateCheckResponse> result = await Check();

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.UpdateAvailable);
    }

    [Theory]
    [InlineData("0.0.0", RunningCopy.ThisCopy)]
    [InlineData("0.0.0", RunningCopy.AnotherCopy)]
    [InlineData(Installed, RunningCopy.NoInstalledApp)]
    [InlineData(Installed, RunningCopy.AnotherCopy)]
    public async Task Handle_AnyBuild_LogsWhereItRunsFromWithNoPath(string installed, RunningCopy runningCopy)
    {
        // Arrange
        RunsAs(runningCopy);
        ReturnsReleases(Release("desktop-v0.3.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        await sut.Handle(new CheckForAppUpdateQuery(installed), CancellationToken.None);

        // Assert
        CapturingLoggerFactory.LogEntry logged = logs.Entries.Where(entry => entry.EventId.Id == 5316).ShouldHaveSingleItem();
        logged.Level.ShouldBe(LogLevel.Information);
        logged.Message.ShouldBe($"The desktop app checked where it runs from: {runningCopy}");
        logs.Entries.ShouldNotContain(entry => entry.EventId.Id == 5317);
    }

    [Fact]
    public async Task Handle_NoAnswerWhereItRunsFrom_LogsAWarningInstead()
    {
        // Arrange
        RunsAs(RunningCopy.Unknown);
        ReturnsReleases(Release("desktop-v0.3.0"));
        using CapturingLoggerFactory logs = new();
        CheckForAppUpdateQueryHandler sut = new(_releaseClient, _workspace, _installedCopy, logs.CreateLogger<CheckForAppUpdateQueryHandler>());

        // Act
        await sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None);

        // Assert
        logs.Entries.Where(entry => entry.EventId.Id == 5317).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        logs.Entries.ShouldNotContain(entry => entry.EventId.Id == 5316);
    }

    [Fact]
    public async Task Handle_ADevelopmentBuildCopy_IsStillADevelopmentBuild()
    {
        // Arrange: a pull request's build is 0.0.0, and it must never update, copy or not.
        RunsAs(RunningCopy.AnotherCopy);

        // Act
        Result<AppUpdateCheckResponse> result = await _sut.Handle(new CheckForAppUpdateQuery("0.0.0"), CancellationToken.None);

        // Assert
        result.Value.Outcome.ShouldBe(AppUpdateCheckOutcome.DevelopmentBuild);
    }

    public CheckForAppUpdateQueryHandlerTests()
    {
        _installedCopy.Check().Returns(RunningCopy.ThisCopy);
        _sut = new CheckForAppUpdateQueryHandler(
            _releaseClient, _workspace, _installedCopy, NullLogger<CheckForAppUpdateQueryHandler>.Instance);
    }

    private static GitHubRelease Release(string tag)
    {
        string version = tag.StartsWith("desktop-v", StringComparison.Ordinal) ? tag["desktop-v".Length..] : tag;
        return new GitHubRelease(
            tag,
            IsDraft: false,
            IsPrerelease: false,
            [
                Asset(tag, $"LotroPoPolsku-Setup-{version}.exe"),
                Asset(tag, $"LotroPoPolsku-Setup-{version}.exe.sha256"),
                Asset(tag, $"LotroPoPolsku-Setup-{version}.exe.sha256.sig")
            ]);
    }

    private static GitHubReleaseAsset Asset(string tag, string name) =>
        new(name, new Uri($"https://github.com/koniecdev/LotroKoniecDev/releases/download/{tag}/{name}"));

    private void HasRecord(AppUpdateRecordKind kind, string version, TimeSpan age, bool deleted = true) =>
        _workspace.TakeUpdateRecord().Returns(new TakenUpdateRecord(kind, version, age, deleted));

    private void InstallerLeftItsMarker() => _workspace.HasUnfinishedInstall().Returns(true);

    private void RunsAs(RunningCopy runningCopy) => _installedCopy.Check().Returns(runningCopy);

    private void ReturnsReleases(params GitHubRelease[] releases) =>
        _releaseClient.ListReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(Result.Success<IReadOnlyList<GitHubRelease>>(releases));

    private Task<Result<AppUpdateCheckResponse>> Check() =>
        _sut.Handle(new CheckForAppUpdateQuery(Installed), CancellationToken.None).AsTask();
}

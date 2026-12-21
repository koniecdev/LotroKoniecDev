using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.AppUpdating;

internal sealed partial class CheckForAppUpdateQueryHandler
    : IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>>
{
    private readonly IGitHubReleaseClient _releaseClient;
    private readonly IAppUpdateWorkspace _workspace;
    private readonly IInstalledCopyCheck _installedCopyCheck;
    private readonly ILogger<CheckForAppUpdateQueryHandler> _logger;

    public async ValueTask<Result<AppUpdateCheckResponse>> Handle(
        CheckForAppUpdateQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Runs before the version check, so a developer build cleans up too.
        _workspace.CleanUpOldDownloads();

        // Logged for a developer build too, so the release workflow proves the answer on a pull request.
        RunningCopy runningCopy = CheckRunningCopy();

        bool unfinishedInstall = _workspace.HasUnfinishedInstall();
        if (unfinishedInstall)
        {
            LogUnfinishedInstall(_logger, query.InstalledVersion);
        }

        // Also before the version check: the record acts once, and the release smoke test runs a
        // developer build (spec 0016, "The update record"). A copy takes its record too, but it never tries
        // again, so it does not skip: it says why it never updates (#1712).
        if (TakeFailedAttempt(query, unfinishedInstall, out bool repairWaits) is { } failedAttempt
            && runningCopy is not RunningCopy.AnotherCopy)
        {
            LogSkipped(_logger, failedAttempt.Kind.ToString(), failedAttempt.Version);

            // Any program of the player can write the record, so only a version goes on into a report (#1723).
            string? failedVersion = DesktopVersion.TryParse(failedAttempt.Version, out DesktopVersion? version) ? version.ToString() : null;
            return Result.Success(AppUpdateCheckResponse.Skipped(failedAttempt.Kind, failedVersion));
        }

        if (!DesktopVersion.TryParse(query.InstalledVersion, out DesktopVersion? installed) || installed.IsDevelopmentBuild)
        {
            return Result.Success(AppUpdateCheckResponse.DevelopmentBuild());
        }

        if (runningCopy is RunningCopy.AnotherCopy)
        {
            return Result.Success(AppUpdateCheckResponse.NotTheInstalledCopy());
        }

        Result<IReadOnlyList<GitHubRelease>> releases = await _releaseClient.ListReleasesAsync(cancellationToken);
        if (releases.IsFailure)
        {
            return Result.Success(Failed(releases.Error));
        }

        AvailableAppUpdate? newest = FindNewestRelease(releases.Value, out bool awaitsSignature);
        if (newest is null)
        {
            // A release the maintainer has not signed yet is not offered, and it is no failure either:
            // the check shows nothing until he signs it (ADR-0080).
            return awaitsSignature
                ? Result.Success(AppUpdateCheckResponse.UpToDate())
                : Result.Success(Failed(DomainErrors.AppUpdate.NoDesktopRelease));
        }

        if (!newest.Version.IsNewerThan(installed))
        {
            // The installer's marker says some files may still be old or new, so the same version goes
            // over them once more (spec 0016, "An install that fails").
            if (unfinishedInstall && !repairWaits && newest.Version == installed)
            {
                LogReinstalling(_logger, installed.ToString());
                return Result.Success(AppUpdateCheckResponse.UpdateAvailable(newest));
            }

            return Result.Success(AppUpdateCheckResponse.UpToDate());
        }

        LogUpdateAvailable(_logger, installed.ToString(), newest.Version.ToString());
        return Result.Success(AppUpdateCheckResponse.UpdateAvailable(newest));
    }

    public CheckForAppUpdateQueryHandler(
        IGitHubReleaseClient releaseClient,
        IAppUpdateWorkspace workspace,
        IInstalledCopyCheck installedCopyCheck,
        ILogger<CheckForAppUpdateQueryHandler> logger)
    {
        _releaseClient = releaseClient;
        _workspace = workspace;
        _installedCopyCheck = installedCopyCheck;
        _logger = logger;
    }

    private RunningCopy CheckRunningCopy()
    {
        RunningCopy runningCopy = _installedCopyCheck.Check();
        if (runningCopy is RunningCopy.Unknown)
        {
            LogRunningCopyUnknown(_logger);
        }
        else
        {
            LogRunningCopy(_logger, runningCopy.ToString());
        }

        return runningCopy;
    }

    /// <summary>
    /// The failed attempt this start skips the update for, or <c>null</c>: a failed download skips the next
    /// start once, and a failed install only the installer's own restart (owner decision of 2026-12-08 on
    /// #1679). <paramref name="repairWaits"/> holds the repair of an unfinished install at Setup's own start
    /// after a success, so a marker Setup could not delete never installs in a loop (spec 0016, "The update record").
    /// </summary>
    private TakenUpdateRecord? TakeFailedAttempt(CheckForAppUpdateQuery query, bool unfinishedInstall, out bool repairWaits)
    {
        repairWaits = false;
        TakenUpdateRecord? record = _workspace.TakeUpdateRecord();
        if (record is null)
        {
            return null;
        }

        if (!record.Deleted)
        {
            LogRecordProblem(_logger, "it could not be deleted");
        }

        switch (record.Kind)
        {
            case AppUpdateRecordKind.DownloadFailed:
                return record.Deleted ? record : null;
            case AppUpdateRecordKind.InstallStarted when NamesTheInstalledVersion(record, query) && !unfinishedInstall:
                LogInstalled(_logger, record.Version);
                return null;
            case AppUpdateRecordKind.InstallStarted when NamesTheInstalledVersion(record, query) && !query.StartedAfterFailedInstall && IsFresh(record):
                LogInstalled(_logger, record.Version);
                repairWaits = true;
                return null;
            case AppUpdateRecordKind.InstallStarted:
                return query.StartedAfterFailedInstall && IsFresh(record) ? record : null;
            default:
                // Only the installer's restart after a failed install carries the flag, so a record that
                // cannot be read still stops a loop of installs with nobody at the PC.
                LogRecordProblem(_logger, "it could not be read");
                return query.StartedAfterFailedInstall
                    ? record with { Kind = AppUpdateRecordKind.InstallStarted }
                    : null;
        }
    }

    /// <summary>
    /// The highest published desktop release that carries all three files at GitHub's own release
    /// addresses. Drafts, prereleases, the server's <c>v</c> releases, a release the maintainer has not
    /// signed yet and anything off the naming contract are skipped, so a half-done release is never
    /// offered. The signature itself is checked by the install (ADR-0080).
    /// </summary>
    private static AvailableAppUpdate? FindNewestRelease(IReadOnlyList<GitHubRelease> releases, out bool awaitsSignature)
    {
        awaitsSignature = false;
        AvailableAppUpdate? newest = null;
        foreach (GitHubRelease release in releases)
        {
            if (release.IsDraft
                || release.IsPrerelease
                || !DesktopReleasePolicy.TryParseTag(release.TagName, out DesktopVersion? version))
            {
                continue;
            }

            Uri? installerUri = FindAssetUri(release, version, DesktopReleasePolicy.InstallerAssetName(version));
            Uri? checksumUri = FindAssetUri(release, version, DesktopReleasePolicy.ChecksumAssetName(version));
            Uri? signatureUri = FindAssetUri(release, version, DesktopReleasePolicy.SignatureAssetName(version));
            if (installerUri is null || checksumUri is null)
            {
                continue;
            }

            if (signatureUri is null)
            {
                awaitsSignature = true;
                continue;
            }

            if (newest is null || version.IsNewerThan(newest.Version))
            {
                newest = new AvailableAppUpdate(version, installerUri, checksumUri);
            }
        }

        return newest;
    }

    private static bool NamesTheInstalledVersion(TakenUpdateRecord record, CheckForAppUpdateQuery query) =>
        string.Equals(record.Version, query.InstalledVersion, StringComparison.Ordinal);

    private static bool IsFresh(TakenUpdateRecord record) =>
        record.Age.Duration() <= DesktopReleasePolicy.FailedInstallSkipWindow;

    private static Uri? FindAssetUri(GitHubRelease release, DesktopVersion version, string assetName)
    {
        Uri expected = DesktopReleasePolicy.DownloadUri(version, assetName);
        return release.Assets.Any(asset =>
            string.Equals(asset.Name, assetName, StringComparison.Ordinal) && asset.DownloadUri == expected)
            ? expected
            : null;
    }

    /// <summary>
    /// A refused host may be an attack, so it is a Warning; being offline or rate limited is the normal
    /// result of the player's network (#977).
    /// </summary>
    private AppUpdateCheckResponse Failed(Error error)
    {
        if (error.Code == DomainErrors.AppUpdate.HostRefusedCode)
        {
            LogCheckRefusedHost(_logger, error.Message);
        }
        else
        {
            LogCheckFailed(_logger, error.Code, error.Message);
        }

        return AppUpdateCheckResponse.CheckFailed(error);
    }

    [LoggerMessage(
        EventId = EventIds.AppUpdateAvailable,
        Level = LogLevel.Information,
        Message = "Desktop app {Installed} found a newer release {Available}")]
    private static partial void LogUpdateAvailable(ILogger logger, string installed, string available);

    [LoggerMessage(
        EventId = EventIds.AppUpdateSkipped,
        Level = LogLevel.Information,
        Message = "The desktop app skipped its update at this start: the last attempt ({Attempt}) at {Version} failed")]
    private static partial void LogSkipped(ILogger logger, string attempt, string version);

    [LoggerMessage(
        EventId = EventIds.AppUpdateInstalled,
        Level = LogLevel.Information,
        Message = "The desktop app was updated to {Version}")]
    private static partial void LogInstalled(ILogger logger, string version);

    /// <summary>Only a failed install that could not put every file back leaves the marker (#977).</summary>
    [LoggerMessage(
        EventId = EventIds.AppUpdateUnfinishedInstall,
        Level = LogLevel.Warning,
        Message = "The last install of the desktop app did not finish, so its files may be mixed; {Installed} runs now")]
    private static partial void LogUnfinishedInstall(ILogger logger, string? installed);

    [LoggerMessage(
        EventId = EventIds.AppUpdateReinstalling,
        Level = LogLevel.Information,
        Message = "The desktop app offers {Version} again, because its last install did not finish")]
    private static partial void LogReinstalling(ILogger logger, string version);

    /// <summary>Only the app writes the record, so a broken one should never happen (#977).</summary>
    [LoggerMessage(
        EventId = EventIds.AppUpdateRecordProblem,
        Level = LogLevel.Warning,
        Message = "The desktop app's update record was ignored: {Problem}")]
    private static partial void LogRecordProblem(ILogger logger, string problem);

    /// <summary>No path goes into the line: the install's path is a value any program of the player can write (#1760).</summary>
    [LoggerMessage(
        EventId = EventIds.AppUpdateRunningCopy,
        Level = LogLevel.Information,
        Message = "The desktop app checked where it runs from: {RunningCopy}")]
    private static partial void LogRunningCopy(ILogger logger, string runningCopy);

    /// <summary>A read of the player's own registry or program file should never fail (#977).</summary>
    [LoggerMessage(
        EventId = EventIds.AppUpdateRunningCopyUnknown,
        Level = LogLevel.Warning,
        Message = "The desktop app could not tell whether it runs from its install folder, so its update check goes on")]
    private static partial void LogRunningCopyUnknown(ILogger logger);

    [LoggerMessage(
        EventId = EventIds.AppUpdateCheckFailed,
        Level = LogLevel.Information,
        Message = "The desktop app's update check did not finish ({Code}): {Error}")]
    private static partial void LogCheckFailed(ILogger logger, string code, string error);

    [LoggerMessage(
        EventId = EventIds.AppUpdateHostRefused,
        Level = LogLevel.Warning,
        Message = "The desktop app's update check refused an answer from outside GitHub: {Error}")]
    private static partial void LogCheckRefusedHost(ILogger logger, string error);
}

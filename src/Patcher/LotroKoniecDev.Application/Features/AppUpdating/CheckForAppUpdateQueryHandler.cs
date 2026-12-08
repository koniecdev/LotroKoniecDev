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
    private readonly ILogger<CheckForAppUpdateQueryHandler> _logger;

    public async ValueTask<Result<AppUpdateCheckResponse>> Handle(
        CheckForAppUpdateQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Runs before the version check, so a developer build cleans up too.
        _workspace.CleanUpOldDownloads();

        // Also before the version check: the record acts once, and the release smoke test runs a
        // developer build (spec 0016, "The update record").
        if (TakeFailedAttempt(query) is { } failedAttempt)
        {
            LogSkipped(_logger, failedAttempt.Kind.ToString(), failedAttempt.Version);
            return Result.Success(AppUpdateCheckResponse.Skipped(failedAttempt.Kind));
        }

        if (!DesktopVersion.TryParse(query.InstalledVersion, out DesktopVersion? installed) || installed.IsDevelopmentBuild)
        {
            return Result.Success(AppUpdateCheckResponse.DevelopmentBuild());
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
            return Result.Success(AppUpdateCheckResponse.UpToDate());
        }

        LogUpdateAvailable(_logger, installed.ToString(), newest.Version.ToString());
        return Result.Success(AppUpdateCheckResponse.UpdateAvailable(newest));
    }

    public CheckForAppUpdateQueryHandler(
        IGitHubReleaseClient releaseClient,
        IAppUpdateWorkspace workspace,
        ILogger<CheckForAppUpdateQueryHandler> logger)
    {
        _releaseClient = releaseClient;
        _workspace = workspace;
        _logger = logger;
    }

    /// <summary>
    /// The failed attempt this start skips the update for, or <c>null</c>. A failed download skips the
    /// next start, once. A failed install skips only the installer's own restart, so the app never
    /// installs in a loop with nobody at the PC, and the player's next start tries again (owner decision
    /// of 2026-12-08 on #1679). A record that cannot be deleted never skips for good: the download's
    /// skips only once deleted, and the install's only on the installer's restart and while it is fresh.
    /// A record that cannot be read skips only the installer's restart.
    /// </summary>
    private TakenUpdateRecord? TakeFailedAttempt(CheckForAppUpdateQuery query)
    {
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
            case AppUpdateRecordKind.InstallStarted when string.Equals(record.Version, query.InstalledVersion, StringComparison.Ordinal):
                LogInstalled(_logger, record.Version);
                return null;
            case AppUpdateRecordKind.InstallStarted:
                return query.StartedAfterFailedInstall && record.Age.Duration() <= DesktopReleasePolicy.FailedInstallSkipWindow
                    ? record
                    : null;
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

    /// <summary>Only the app writes the record, so a broken one should never happen (#977).</summary>
    [LoggerMessage(
        EventId = EventIds.AppUpdateRecordProblem,
        Level = LogLevel.Warning,
        Message = "The desktop app's update record was ignored: {Problem}")]
    private static partial void LogRecordProblem(ILogger logger, string problem);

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

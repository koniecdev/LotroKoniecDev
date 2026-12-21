using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.Application.Features.AppUpdating;

public enum AppUpdateCheckOutcome
{
    /// <summary>An unstamped build (0.0.0). Nothing was asked.</summary>
    DevelopmentBuild,

    /// <summary>
    /// No desktop release the app may install is newer than the app. A newer one the maintainer has
    /// not signed yet counts as none.
    /// </summary>
    UpToDate,

    /// <summary>
    /// A newer desktop release with all three files exists, or the installed version's own release when
    /// its last install did not finish (spec 0016, "An install that fails").
    /// </summary>
    UpdateAvailable,

    /// <summary>
    /// The check did not finish, or found no desktop release at all. The app keeps running on its
    /// version and shows why.
    /// </summary>
    CheckFailed,

    /// <summary>
    /// This one start asked nothing, because the last attempt failed (owner decision of 2026-12-08 on
    /// #1679). The next start checks again.
    /// </summary>
    Skipped,

    /// <summary>
    /// The running program is a copy, and the install on record holds another one. The installer would update
    /// that one, so this copy asked nothing and stays on its version (#1712).
    /// </summary>
    NotTheInstalledCopy
}

/// <summary>
/// A release the app may install: both download addresses already passed the policy, and the release
/// carries its signature file, whose address the install builds from the version.
/// </summary>
public sealed record AvailableAppUpdate(DesktopVersion Version, Uri InstallerUri, Uri ChecksumUri);

/// <param name="SkippedAfter">What failed last time, for <see cref="AppUpdateCheckOutcome.Skipped"/>.</param>
/// <param name="SkippedVersion">The version that failed last time, or <c>null</c> when its record holds none.</param>
public sealed record AppUpdateCheckResponse(
    AppUpdateCheckOutcome Outcome,
    AvailableAppUpdate? Update,
    Error? Failure,
    AppUpdateRecordKind? SkippedAfter = null,
    string? SkippedVersion = null)
{
    public static AppUpdateCheckResponse DevelopmentBuild() => new(AppUpdateCheckOutcome.DevelopmentBuild, null, null);

    public static AppUpdateCheckResponse UpToDate() => new(AppUpdateCheckOutcome.UpToDate, null, null);

    public static AppUpdateCheckResponse UpdateAvailable(AvailableAppUpdate update) =>
        new(AppUpdateCheckOutcome.UpdateAvailable, update, null);

    public static AppUpdateCheckResponse CheckFailed(Error failure) =>
        new(AppUpdateCheckOutcome.CheckFailed, null, failure);

    public static AppUpdateCheckResponse Skipped(AppUpdateRecordKind failedAttempt, string? failedVersion = null) =>
        new(AppUpdateCheckOutcome.Skipped, null, null, failedAttempt, failedVersion);

    public static AppUpdateCheckResponse NotTheInstalledCopy() => new(AppUpdateCheckOutcome.NotTheInstalledCopy, null, null);
}

using System.Diagnostics.CodeAnalysis;

namespace LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

/// <summary>
/// The website's copy of the rule the desktop app uses to offer an update (spec 0016, "Release assets" and
/// "Update check"): where the releases are, how a desktop release and its three files are named, and which
/// release is offered. The download button offers exactly what the app would install (owner decision 2 of
/// 2026-12-15 on #1650). <c>DesktopReleaseRuleParityTests</c> keeps it in step with the patcher's
/// <c>DesktopReleasePolicy</c>.
/// </summary>
internal static class DesktopReleaseRule
{
    public const string TagPrefix = "desktop-v";

    public const long MaxReleaseListBytes = 32 * 1024 * 1024;

    private const string RepositoryOwner = "koniecdev";

    private const string RepositoryName = "LotroKoniecDev";

    /// <summary>
    /// The first page of the list, never <c>/releases/latest</c>: GitHub's "Latest" belongs to the server's
    /// releases.
    /// </summary>
    public static readonly Uri ReleasesListUri =
        new($"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases?per_page=100");

    public static string InstallerAssetName(DesktopReleaseVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        return $"LotroPoPolsku-Setup-{version}.exe";
    }

    public static string ChecksumAssetName(DesktopReleaseVersion version) => InstallerAssetName(version) + ".sha256";

    public static string SignatureAssetName(DesktopReleaseVersion version) => ChecksumAssetName(version) + ".sig";

    public static Uri DownloadUri(DesktopReleaseVersion version, string assetName)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);

        return new Uri(
            $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/download/{TagPrefix}{version}/{assetName}");
    }

    public static bool TryParseTag(string? tagName, [NotNullWhen(true)] out DesktopReleaseVersion? version)
    {
        version = null;
        return tagName is not null
               && tagName.StartsWith(TagPrefix, StringComparison.Ordinal)
               && DesktopReleaseVersion.TryParse(tagName[TagPrefix.Length..], out version);
    }

    /// <summary>
    /// The installer of the highest published desktop release that carries all three files at GitHub's own
    /// release addresses. A release with no signature file yet is skipped: the owner signs a release only
    /// after he installed it himself. Only the file's presence is checked; the app checks the signature
    /// itself when it installs an update (ADR-0080), and #1740 brings that check to the website.
    /// </summary>
    /// <returns>The address built from the version, never the one GitHub sent, or <c>null</c>.</returns>
    public static Uri? FindNewestInstaller(IReadOnlyList<PublishedRelease> releases)
    {
        ArgumentNullException.ThrowIfNull(releases);

        DesktopReleaseVersion? newestVersion = null;
        Uri? newestInstaller = null;
        foreach (PublishedRelease release in releases)
        {
            if (release.IsDraft
                || release.IsPrerelease
                || !TryParseTag(release.TagName, out DesktopReleaseVersion? version))
            {
                continue;
            }

            Uri? installerUri = FindAssetUri(release, version, InstallerAssetName(version));
            Uri? checksumUri = FindAssetUri(release, version, ChecksumAssetName(version));
            Uri? signatureUri = FindAssetUri(release, version, SignatureAssetName(version));
            if (installerUri is null || checksumUri is null || signatureUri is null)
            {
                continue;
            }

            if (newestVersion is null || version.IsNewerThan(newestVersion))
            {
                newestVersion = version;
                newestInstaller = installerUri;
            }
        }

        return newestInstaller;
    }

    private static Uri? FindAssetUri(PublishedRelease release, DesktopReleaseVersion version, string assetName)
    {
        Uri expected = DownloadUri(version, assetName);
        return release.Assets.Any(asset =>
            string.Equals(asset.Name, assetName, StringComparison.Ordinal) && asset.DownloadUri == expected)
            ? expected
            : null;
    }
}

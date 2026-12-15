using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;

/// <summary>Releases as GitHub lists them, built from a tag the way the release workflow names its files.</summary>
internal static class PublishedReleaseBuilder
{
    private const string ReleaseDownloads = "https://github.com/koniecdev/LotroKoniecDev/releases/download";

    /// <summary>A published desktop release with its installer, its <c>.sha256</c> and the owner's signature.</summary>
    public static PublishedRelease Signed(string tag, bool isDraft = false, bool isPrerelease = false) =>
        new(tag, isDraft, isPrerelease, [Installer(tag), Checksum(tag), Signature(tag)]);

    /// <summary>Published, but the owner has not signed it yet.</summary>
    public static PublishedRelease AwaitingSignature(string tag) =>
        new(tag, false, false, [Installer(tag), Checksum(tag)]);

    /// <summary>A server release: notes only, no files.</summary>
    public static PublishedRelease Server(string tag) => new(tag, false, false, []);

    public static PublishedRelease WithAssets(string tag, params PublishedReleaseAsset[] assets) =>
        new(tag, false, false, assets);

    public static PublishedReleaseAsset Installer(string tag) => Asset(tag, InstallerName(tag));

    public static PublishedReleaseAsset Checksum(string tag) => Asset(tag, InstallerName(tag) + ".sha256");

    public static PublishedReleaseAsset Signature(string tag) => Asset(tag, InstallerName(tag) + ".sha256.sig");

    public static string InstallerName(string tag) => $"LotroPoPolsku-Setup-{VersionOf(tag)}.exe";

    public static Uri InstallerUri(string tag) => new($"{ReleaseDownloads}/{tag}/{InstallerName(tag)}");

    private static PublishedReleaseAsset Asset(string tag, string name) => new(name, new Uri($"{ReleaseDownloads}/{tag}/{name}"));

    private static string VersionOf(string tag) =>
        tag.StartsWith(DesktopReleaseRule.TagPrefix, StringComparison.Ordinal) ? tag[DesktopReleaseRule.TagPrefix.Length..] : tag;
}

namespace LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

/// <summary>One entry of GitHub's release list, with only the fields the release rule reads.</summary>
internal sealed record PublishedRelease(
    string TagName,
    bool IsDraft,
    bool IsPrerelease,
    IReadOnlyList<PublishedReleaseAsset> Assets);

/// <param name="DownloadUri"><c>null</c> when GitHub sent no absolute address.</param>
internal sealed record PublishedReleaseAsset(string Name, Uri? DownloadUri);

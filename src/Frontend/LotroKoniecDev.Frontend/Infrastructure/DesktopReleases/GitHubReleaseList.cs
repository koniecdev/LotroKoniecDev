using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

/// <summary>
/// Reads GitHub's release list, the same five fields the desktop app reads (spec 0016, "Update check").
/// GitHub is outside our trust boundary (ADR-0067 §7), so an answer that is not that shape is refused whole.
/// </summary>
internal static class GitHubReleaseList
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static bool TryParse(string json, [NotNullWhen(true)] out IReadOnlyList<PublishedRelease>? releases)
    {
        ArgumentNullException.ThrowIfNull(json);

        releases = null;
        ReleaseDto?[]? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ReleaseDto?[]>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (parsed is null || parsed.Any(release => release is null || release.Assets?.Any(asset => asset is null) == true))
        {
            return false;
        }

        releases = parsed.Select(release => ToRelease(release!)).ToList();
        return true;
    }

    private static PublishedRelease ToRelease(ReleaseDto release) =>
        new(
            release.TagName ?? string.Empty,
            release.Draft,
            release.Prerelease,
            (release.Assets ?? []).Select(asset => ToAsset(asset!)).ToList());

    private static PublishedReleaseAsset ToAsset(AssetDto asset) =>
        new(
            asset.Name ?? string.Empty,
            Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out Uri? downloadUri) ? downloadUri : null);

    private sealed record ReleaseDto(string? TagName, bool Draft, bool Prerelease, AssetDto?[]? Assets);

    private sealed record AssetDto(string? Name, string? BrowserDownloadUrl);
}

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using static LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases.PublishedReleaseBuilder;
using AppCheckResult = LotroKoniecDev.Domain.Core.Monads.Result<LotroKoniecDev.Application.Features.AppUpdating.AppUpdateCheckResponse>;
using PatcherResult = LotroKoniecDev.Domain.Core.Monads.Result;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;

/// <summary>
/// The website may not reference the patcher, so it keeps its own copy of the desktop app's release rule
/// (#1650). These tests are the only thing that keeps the two copies in step: the download button must offer
/// exactly the release the app would install (owner decision 2 of 2026-12-15). Change one copy, change the
/// other in the same commit.
/// </summary>
public sealed class DesktopReleaseRuleParityTests
{
    /// <summary>Below every version in the cases, so the app's check offers whatever its rule picks.</summary>
    private const string InstalledVersion = "0.0.1";

    private static readonly Dictionary<string, PublishedRelease[]> ReleaseLists = new(StringComparer.Ordinal)
    {
        ["no releases"] = [],
        ["one signed release"] = [Signed("desktop-v0.3.0")],
        ["server releases only"] = [Server("v0.15.0"), Server("v0.14.0")],
        ["server releases with higher numbers around"] = [Server("v9.0.0"), Signed("desktop-v0.3.0"), Server("v0.15.0")],
        ["highest not signed yet"] = [AwaitingSignature("desktop-v0.4.0"), Signed("desktop-v0.3.0")],
        ["nothing signed yet"] = [AwaitingSignature("desktop-v0.4.0")],
        ["highest is a draft"] = [Signed("desktop-v0.4.0", isDraft: true), Signed("desktop-v0.3.0")],
        ["highest is a prerelease"] = [Signed("desktop-v0.4.0", isPrerelease: true), Signed("desktop-v0.3.0")],
        ["tags off the contract"] =
        [
            Signed("desktop-v01.0.0"), Signed("desktop-v2.0"), Signed("desktop-v3.0.0-rc1"), Signed("Desktop-v4.0.0"),
            Signed("desktop-v0.3.0")
        ],
        ["listed by date"] = [Signed("desktop-v0.9.1"), Signed("desktop-v0.10.0"), Signed("desktop-v0.9.0")],
        ["installer on another host"] =
        [
            WithAssets(
                "desktop-v0.4.0",
                new PublishedReleaseAsset(InstallerName("desktop-v0.4.0"), new Uri("https://evil.example/LotroPoPolsku-Setup-0.4.0.exe")),
                Checksum("desktop-v0.4.0"),
                Signature("desktop-v0.4.0")),
            Signed("desktop-v0.3.0")
        ],
        ["file name in another case"] =
        [
            WithAssets(
                "desktop-v0.4.0",
                new PublishedReleaseAsset("lotropopolsku-setup-0.4.0.exe", InstallerUri("desktop-v0.4.0")),
                Checksum("desktop-v0.4.0"),
                Signature("desktop-v0.4.0")),
            Signed("desktop-v0.3.0")
        ],
        ["checksum missing"] =
        [
            WithAssets("desktop-v0.4.0", Installer("desktop-v0.4.0"), Signature("desktop-v0.4.0")),
            Signed("desktop-v0.3.0")
        ],
        ["file with no address"] =
        [
            WithAssets(
                "desktop-v0.4.0",
                new PublishedReleaseAsset(InstallerName("desktop-v0.4.0"), null),
                Checksum("desktop-v0.4.0"),
                Signature("desktop-v0.4.0")),
            Signed("desktop-v0.3.0")
        ]
    };

    public static TheoryData<string> ReleaseListNames => new(ReleaseLists.Keys);

    public static TheoryData<string> Tags =>
    [
        "desktop-v0.0.0", "desktop-v0.3.0", "desktop-v1.22.333", "desktop-v999999999.999999999.999999999",
        "desktop-v1234567890.0.0", "desktop-v01.2.3", "desktop-v1.02.3", "desktop-v1.2", "desktop-v1.2.3.4",
        "desktop-v1.2.3-beta", "desktop-v1.2.3 ", " desktop-v1.2.3", "desktop-v-1.2.3", "desktop-v+1.2.3",
        "desktop-v1.2.3\n", "desktop-v١.٢.٣", "Desktop-v1.2.3", "desktop-1.2.3", "v1.2.3", "desktop-v", ""
    ];

    [Theory]
    [MemberData(nameof(ReleaseListNames))]
    public async Task FindNewestInstaller_SameReleaseList_OffersWhatTheAppWouldInstall(string listName)
    {
        // Arrange
        PublishedRelease[] releases = ReleaseLists[listName];
        using ServiceProvider app = AppOver(releases);
        IQueryHandler<CheckForAppUpdateQuery, AppCheckResult> appCheck =
            app.GetRequiredService<IQueryHandler<CheckForAppUpdateQuery, AppCheckResult>>();

        // Act
        Uri? offeredByTheWebsite = DesktopReleaseRule.FindNewestInstaller(releases);
        AppCheckResult appAnswer = await appCheck.Handle(
            new CheckForAppUpdateQuery(InstalledVersion), CancellationToken.None);

        // Assert
        appAnswer.IsSuccess.ShouldBeTrue();
        Uri? installedByTheApp = appAnswer.Value.Outcome == AppUpdateCheckOutcome.UpdateAvailable
            ? appAnswer.Value.Update.ShouldNotBeNull().InstallerUri
            : null;
        offeredByTheWebsite.ShouldBe(installedByTheApp);
    }

    [Theory]
    [MemberData(nameof(Tags))]
    public void TryParseTag_SameTag_ReadsTheSameVersionAsTheApp(string tag)
    {
        bool websiteParsed = DesktopReleaseRule.TryParseTag(tag, out DesktopReleaseVersion? websiteVersion);
        bool appParsed = DesktopReleasePolicy.TryParseTag(tag, out DesktopVersion? appVersion);

        websiteParsed.ShouldBe(appParsed);
        (websiteVersion?.ToString()).ShouldBe(appVersion?.ToString());
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 3, 0)]
    [InlineData(1, 22, 333)]
    [InlineData(999999999, 999999999, 999999999)]
    public void FileNamesAndAddresses_SameVersion_MatchTheApp(int major, int minor, int patch)
    {
        DesktopReleaseVersion websiteVersion = new(major, minor, patch);
        DesktopVersion appVersion = new(major, minor, patch);

        DesktopReleaseRule.InstallerAssetName(websiteVersion).ShouldBe(DesktopReleasePolicy.InstallerAssetName(appVersion));
        DesktopReleaseRule.ChecksumAssetName(websiteVersion).ShouldBe(DesktopReleasePolicy.ChecksumAssetName(appVersion));
        DesktopReleaseRule.SignatureAssetName(websiteVersion).ShouldBe(DesktopReleasePolicy.SignatureAssetName(appVersion));
        string installer = DesktopReleaseRule.InstallerAssetName(websiteVersion);
        DesktopReleaseRule.DownloadUri(websiteVersion, installer).OriginalString
            .ShouldBe(DesktopReleasePolicy.DownloadUri(appVersion, installer).OriginalString);
    }

    [Fact]
    public void ListAddressAndLimits_MatchTheApp()
    {
        DesktopReleaseRule.ReleasesListUri.OriginalString.ShouldBe(DesktopReleasePolicy.ReleasesListUri.OriginalString);
        DesktopReleaseRule.TagPrefix.ShouldBe(DesktopReleasePolicy.TagPrefix);
        DesktopReleaseRule.MaxReleaseListBytes.ShouldBe(DesktopReleasePolicy.MaxReleaseListBytes);
    }

    /// <summary>The app's own registration, over a stub GitHub client, as the installed app sees it.</summary>
    private static ServiceProvider AppOver(IEnumerable<PublishedRelease> releases)
    {
        IInstalledCopyCheck installedCopyCheck = Substitute.For<IInstalledCopyCheck>();
        installedCopyCheck.Check().Returns(RunningCopy.ThisCopy);
        IGitHubReleaseClient releaseClient = Substitute.For<IGitHubReleaseClient>();
        IReadOnlyList<GitHubRelease> appReleases = releases
            .Select(release => new GitHubRelease(
                release.TagName,
                release.IsDraft,
                release.IsPrerelease,
                release.Assets.Select(asset => new GitHubReleaseAsset(asset.Name, asset.DownloadUri)).ToList()))
            .ToList();
        releaseClient.ListReleasesAsync(Arg.Any<CancellationToken>())
            .Returns(PatcherResult.Success(appReleases));

        return new ServiceCollection()
            .AddLogging()
            .AddApplicationServices()
            .AddSingleton(releaseClient)
            .AddSingleton(Substitute.For<IAppUpdateWorkspace>())
            .AddSingleton(installedCopyCheck)
            .BuildServiceProvider();
    }
}

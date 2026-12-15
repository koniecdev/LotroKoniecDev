using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;
using static LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases.PublishedReleaseBuilder;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;

/// <summary>
/// Which installer the download button offers (#1650): exactly the release the desktop app would install
/// (spec 0016, "Update check").
/// </summary>
public sealed class DesktopReleaseRuleTests
{
    [Fact]
    public void FindNewestInstaller_ASignedDesktopRelease_OffersItsInstallerAtGitHubsReleaseAddress()
    {
        Uri? installer = DesktopReleaseRule.FindNewestInstaller([Signed("desktop-v0.3.0")]);

        installer.ShouldNotBeNull().AbsoluteUri.ShouldBe(
            "https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe");
    }

    [Fact]
    public void FindNewestInstaller_NoReleases_OffersNothing()
    {
        DesktopReleaseRule.FindNewestInstaller([]).ShouldBeNull();
    }

    [Fact]
    public void FindNewestInstaller_OnlyServerReleases_OffersNothing()
    {
        DesktopReleaseRule.FindNewestInstaller([Server("v0.15.0"), Server("v0.14.0")]).ShouldBeNull();
    }

    [Fact]
    public void FindNewestInstaller_ServerReleasesWithHigherNumbersAround_OffersTheDesktopRelease()
    {
        Uri? installer = DesktopReleaseRule.FindNewestInstaller(
            [Server("v0.15.0"), Signed("desktop-v0.3.0"), Server("v9.0.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.3.0"));
    }

    [Fact]
    public void FindNewestInstaller_TheHighestReleaseIsNotSignedYet_OffersTheHighestSignedOne()
    {
        // The owner signs a release only after he installed and started it himself (spec 0016, "Signing").
        Uri? installer = DesktopReleaseRule.FindNewestInstaller(
            [AwaitingSignature("desktop-v0.4.0"), Signed("desktop-v0.3.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.3.0"));
    }

    [Fact]
    public void FindNewestInstaller_NoReleaseIsSignedYet_OffersNothing()
    {
        DesktopReleaseRule.FindNewestInstaller([AwaitingSignature("desktop-v0.4.0")]).ShouldBeNull();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void FindNewestInstaller_ADraftOrPrereleaseIsHighest_SkipsIt(bool isDraft, bool isPrerelease)
    {
        Uri? installer = DesktopReleaseRule.FindNewestInstaller(
            [Signed("desktop-v0.4.0", isDraft, isPrerelease), Signed("desktop-v0.3.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.3.0"));
    }

    [Theory]
    [InlineData("desktop-v01.2.3")]
    [InlineData("desktop-v1.2")]
    [InlineData("desktop-v1.2.3.4")]
    [InlineData("desktop-v1.2.3-beta")]
    [InlineData("desktop-v1.2.3 ")]
    [InlineData("desktop-v1234567890.0.0")]
    [InlineData("Desktop-v9.0.0")]
    [InlineData("desktop-9.0.0")]
    [InlineData("desktop-v")]
    [InlineData("")]
    public void FindNewestInstaller_ATagOffTheContract_SkipsIt(string tag)
    {
        Uri? installer = DesktopReleaseRule.FindNewestInstaller([Signed(tag), Signed("desktop-v0.3.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.3.0"));
    }

    [Fact]
    public void FindNewestInstaller_ListedByDate_OffersTheHighestVersion()
    {
        // GitHub lists by date, and a later fix of an older line can come first. 0.10.0 is above 0.9.0 by
        // number, not by text.
        Uri? installer = DesktopReleaseRule.FindNewestInstaller(
            [Signed("desktop-v0.9.1"), Signed("desktop-v0.10.0"), Signed("desktop-v0.9.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.10.0"));
    }

    [Theory]
    [InlineData("https://evil.example/koniecdev/LotroKoniecDev/releases/download/desktop-v0.4.0/LotroPoPolsku-Setup-0.4.0.exe")]
    [InlineData("http://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.4.0/LotroPoPolsku-Setup-0.4.0.exe")]
    [InlineData("https://github.com/someone-else/LotroKoniecDev/releases/download/desktop-v0.4.0/LotroPoPolsku-Setup-0.4.0.exe")]
    [InlineData("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.4.0/LotroPoPolsku-Setup-0.4.0.exe?x=1")]
    [InlineData("https://objects.githubusercontent.com/LotroPoPolsku-Setup-0.4.0.exe")]
    public void FindNewestInstaller_AnInstallerAtAnotherAddress_SkipsTheRelease(string installerAddress)
    {
        PublishedRelease moved = WithAssets(
            "desktop-v0.4.0",
            new PublishedReleaseAsset(InstallerName("desktop-v0.4.0"), new Uri(installerAddress)),
            Checksum("desktop-v0.4.0"),
            Signature("desktop-v0.4.0"));

        Uri? installer = DesktopReleaseRule.FindNewestInstaller([moved, Signed("desktop-v0.3.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.3.0"));
    }

    [Fact]
    public void FindNewestInstaller_AFileNamedInAnotherCase_SkipsTheRelease()
    {
        const string tag = "desktop-v0.4.0";
        PublishedRelease renamed = WithAssets(
            tag,
            new PublishedReleaseAsset("lotropopolsku-setup-0.4.0.exe", InstallerUri(tag)),
            Checksum(tag),
            Signature(tag));

        Uri? installer = DesktopReleaseRule.FindNewestInstaller([renamed, Signed("desktop-v0.3.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.3.0"));
    }

    [Fact]
    public void FindNewestInstaller_AFileWithNoAddress_SkipsTheRelease()
    {
        const string tag = "desktop-v0.4.0";
        PublishedRelease broken = WithAssets(
            tag,
            new PublishedReleaseAsset(InstallerName(tag), null),
            Checksum(tag),
            Signature(tag));

        Uri? installer = DesktopReleaseRule.FindNewestInstaller([broken, Signed("desktop-v0.3.0")]);

        installer.ShouldBe(InstallerUri("desktop-v0.3.0"));
    }

    [Fact]
    public void FindNewestInstaller_GitHubSpellsTheHostInCapitals_OffersTheAddressItBuiltItself()
    {
        // The address that reaches the redirect is the one the rule builds, never GitHub's own string.
        const string tag = "desktop-v0.3.0";
        PublishedRelease shouted = WithAssets(
            tag,
            new PublishedReleaseAsset(
                InstallerName(tag),
                new Uri($"https://GITHUB.COM/koniecdev/LotroKoniecDev/releases/download/{tag}/{InstallerName(tag)}")),
            Checksum(tag),
            Signature(tag));

        Uri? installer = DesktopReleaseRule.FindNewestInstaller([shouted]);

        installer.ShouldNotBeNull().OriginalString.ShouldBe(InstallerUri(tag).OriginalString);
    }
}

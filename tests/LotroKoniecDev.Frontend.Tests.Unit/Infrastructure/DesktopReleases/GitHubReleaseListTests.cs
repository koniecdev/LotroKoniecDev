using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;

/// <summary>
/// The website reads GitHub's own JSON. A real answer, trimmed, proves the fields are mapped right: each asset
/// carries two addresses, and only <c>browser_download_url</c> is the file's.
/// </summary>
public sealed class GitHubReleaseListTests
{
    /// <summary>Trimmed from the real answer of 2026-12-15: one desktop release and one server release.</summary>
    private const string RealAnswer = """
        [
          {
            "url": "https://api.github.com/repos/koniecdev/LotroKoniecDev/releases/481430418",
            "html_url": "https://github.com/koniecdev/LotroKoniecDev/releases/tag/desktop-v0.3.0",
            "id": 481430418,
            "tag_name": "desktop-v0.3.0",
            "name": "desktop-v0.3.0",
            "draft": false,
            "immutable": false,
            "prerelease": false,
            "published_at": "2026-12-14T10:05:56Z",
            "assets": [
              {
                "url": "https://api.github.com/repos/koniecdev/LotroKoniecDev/releases/assets/879003211",
                "id": 879003211,
                "name": "LotroPoPolsku-Setup-0.3.0.exe",
                "label": "",
                "content_type": "application/octet-stream",
                "size": 33380128,
                "browser_download_url": "https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"
              },
              {
                "url": "https://api.github.com/repos/koniecdev/LotroKoniecDev/releases/assets/879003222",
                "id": 879003222,
                "name": "LotroPoPolsku-Setup-0.3.0.exe.sha256",
                "label": "",
                "content_type": "application/octet-stream",
                "size": 96,
                "browser_download_url": "https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256"
              },
              {
                "url": "https://api.github.com/repos/koniecdev/LotroKoniecDev/releases/assets/880120373",
                "id": 880120373,
                "name": "LotroPoPolsku-Setup-0.3.0.exe.sha256.sig",
                "label": "",
                "content_type": "application/octet-stream",
                "size": 501,
                "browser_download_url": "https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256.sig"
              }
            ],
            "body": "Desktop app 0.3.0."
          },
          {
            "url": "https://api.github.com/repos/koniecdev/LotroKoniecDev/releases/480639125",
            "html_url": "https://github.com/koniecdev/LotroKoniecDev/releases/tag/v0.15.0",
            "id": 480639125,
            "tag_name": "v0.15.0",
            "name": "v0.15.0",
            "draft": false,
            "immutable": false,
            "prerelease": false,
            "published_at": "2026-12-13T17:26:08Z",
            "assets": [],
            "body": "Notes for translators."
          }
        ]
        """;

    [Fact]
    public void TryParse_TheRealAnswer_ReadsTheFieldsTheRuleNeeds()
    {
        bool parsed = GitHubReleaseList.TryParse(RealAnswer, out IReadOnlyList<PublishedRelease>? releases);

        parsed.ShouldBeTrue();
        releases.ShouldNotBeNull().Select(release => release.TagName).ShouldBe(["desktop-v0.3.0", "v0.15.0"]);
        PublishedRelease desktop = releases[0];
        desktop.IsDraft.ShouldBeFalse();
        desktop.IsPrerelease.ShouldBeFalse();
        desktop.Assets.Select(asset => asset.Name).ShouldBe(
            ["LotroPoPolsku-Setup-0.3.0.exe", "LotroPoPolsku-Setup-0.3.0.exe.sha256", "LotroPoPolsku-Setup-0.3.0.exe.sha256.sig"]);
        desktop.Assets[0].DownloadUri.ShouldBe(
            new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"));
        releases[1].Assets.ShouldBeEmpty();
    }

    [Fact]
    public void TryParse_TheRealAnswer_LeadsTheRuleToThe030Installer()
    {
        GitHubReleaseList.TryParse(RealAnswer, out IReadOnlyList<PublishedRelease>? releases).ShouldBeTrue();

        Uri? installer = DesktopReleaseRule.FindNewestInstaller(releases);

        installer.ShouldBe(
            new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"message":"API rate limit exceeded"}""")]
    [InlineData("[null]")]
    [InlineData("""[{"tag_name":"desktop-v0.3.0","draft":false,"prerelease":false,"assets":[null]}]""")]
    [InlineData("""[{"tag_name":"desktop-v0.3.0","draft":"no","prerelease":false,"assets":[]}]""")]
    [InlineData("[1, 2]")]
    public void TryParse_AnAnswerThatIsNotAReleaseList_IsRefusedWhole(string json)
    {
        bool parsed = GitHubReleaseList.TryParse(json, out IReadOnlyList<PublishedRelease>? releases);

        parsed.ShouldBeFalse();
        releases.ShouldBeNull();
    }

    [Fact]
    public void TryParse_AnEmptyList_IsAListWithNoReleases()
    {
        GitHubReleaseList.TryParse("[]", out IReadOnlyList<PublishedRelease>? releases).ShouldBeTrue();

        releases.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""[{"tag_name":"desktop-v0.3.0","draft":false,"prerelease":false,"assets":[{"name":"a.exe"}]}]""")]
    [InlineData("""[{"tag_name":"desktop-v0.3.0","draft":false,"prerelease":false,"assets":[{"name":"a.exe","browser_download_url":"relative/a.exe"}]}]""")]
    public void TryParse_AnAssetWithNoAbsoluteAddress_KeepsItWithNoAddress(string json)
    {
        GitHubReleaseList.TryParse(json, out IReadOnlyList<PublishedRelease>? releases).ShouldBeTrue();

        releases.ShouldNotBeNull().ShouldHaveSingleItem().Assets.ShouldHaveSingleItem().DownloadUri.ShouldBeNull();
    }
}

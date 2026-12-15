using System.Net;
using LotroKoniecDev.Frontend.Components.Pages.Install;
using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Install;

/// <summary>
/// Calls the download route's handler directly, with no web host. The player sees only a download, never a
/// GitHub page (owner decision 1 of 2026-12-15 on #1650).
/// </summary>
public sealed class InstallEndpointsExtensionsTests : IDisposable
{
    private readonly GitHubStandIn _gitHub = new();
    private readonly DesktopInstallerLocator _locator;

    [Fact]
    public async Task DownloadInstallerAsync_ASignedReleaseExists_RedirectsStraightToItsInstaller()
    {
        // Arrange
        _gitHub.Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0");

        // Act
        IResult result = await InstallEndpointsExtensions.DownloadInstallerAsync(_locator, CancellationToken.None);

        // Assert
        RedirectHttpResult redirect = result.ShouldBeOfType<RedirectHttpResult>();
        redirect.Url.ShouldBe(
            "https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe");
        redirect.Permanent.ShouldBeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task DownloadInstallerAsync_NothingCanBeOffered_GoesBackToTheInstallPageWithTheNotice(HttpStatusCode status)
    {
        // Arrange: never GitHub's release list, and never a 503, which the status pages send to the sign-in notice.
        _gitHub.Answer = () => new HttpResponseMessage(status);

        // Act
        IResult result = await InstallEndpointsExtensions.DownloadInstallerAsync(_locator, CancellationToken.None);

        // Assert
        result.ShouldBeOfType<RedirectHttpResult>().Url.ShouldBe("/instalacja?pobieranie=niedostepne");
    }

    public void Dispose()
    {
        _gitHub.Dispose();
    }

    public InstallEndpointsExtensionsTests()
    {
        IHttpClientFactory httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(DesktopInstallerLocator.HttpClientName).Returns(_ => _gitHub.CreateClient());

        _locator = new DesktopInstallerLocator(
            httpClientFactory,
            TimeProvider.System,
            Substitute.For<IHostApplicationLifetime>(),
            NullLogger<DesktopInstallerLocator>.Instance);
    }
}

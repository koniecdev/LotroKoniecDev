using System.Net;
using System.Text;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Install;

/// <summary>
/// The install page and its download button in the real host (#1650): a click sends the browser straight to
/// the newest signed installer, nothing else calls GitHub, and the call to GitHub carries nothing of ours.
/// </summary>
public sealed class InstallerDownloadTests : IClassFixture<ProductionFrontendFactory>
{
    /// <summary>The name the website gives its GitHub client, which is internal to the Frontend.</summary>
    private const string GitHubClientName = "GitHubReleases";

    /// <summary>No such release exists on the real GitHub, so only the stand-in can lead the button to it.</summary>
    private const string StandInTag = "desktop-v7.8.9";

    private const string StandInInstaller =
        "https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v7.8.9/LotroPoPolsku-Setup-7.8.9.exe";

    private readonly ProductionFrontendFactory _factory;

    [Fact]
    public async Task Get_Download_RedirectsStraightToTheNewestSignedInstaller()
    {
        // Arrange
        ReleaseListServer gitHub = new();
        using WebApplicationFactory<Program> host = CreateHost(gitHub);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync("/download/installer");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldBe(new Uri(StandInInstaller));
        gitHub.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Get_Download_AsksGitHubWithAUserAgentAndNothingOfOurs()
    {
        // Arrange: the website's own clients carry a caller key and the visitor's address (ADR-0054); this one
        // goes to a third party.
        ReleaseListServer gitHub = new();
        using WebApplicationFactory<Program> host = CreateHost(gitHub);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync("/download/installer");

        // Assert
        HttpRequestMessage request = gitHub.LastRequest.ShouldNotBeNull();
        request.RequestUri.ShouldBe(new Uri("https://api.github.com/repos/koniecdev/LotroKoniecDev/releases?per_page=100"));
        request.Headers.UserAgent.ToString().ShouldBe("LotroKoniecDev-Website/1.0");
        request.Headers.Authorization.ShouldBeNull();
        request.Headers.Select(header => header.Key)
            .ShouldNotContain(name => name.StartsWith("X-LOTRO", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Get_DownloadWhileGitHubIsDown_GoesBackToTheInstallPageWithAPolishNotice()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new UnreachableServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync("/download/installer");
        using HttpResponseMessage page = await browser.GetAsync(response.Headers.Location.ShouldNotBeNull().OriginalString);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.OriginalString.ShouldBe("/instalacja?pobieranie=niedostepne");
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).ShouldContain("Spróbuj ponownie za kilka minut");
    }

    [Theory]
    [InlineData("/instalacja")]
    [InlineData("/install")]
    public async Task Get_InstallPage_ShowsTheDownloadButtonWithoutCallingGitHub(string path)
    {
        // Arrange: only a click on the button looks the installer up (owner decision 2 of 2026-12-15).
        ReleaseListServer gitHub = new();
        using WebApplicationFactory<Program> host = CreateHost(gitHub);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(path);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("href=\"/download/installer\"");
        gitHub.Calls.ShouldBe(0);
    }

    public InstallerDownloadTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private WebApplicationFactory<Program> CreateHost(HttpMessageHandler gitHub) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            // Any client this test does not name ends at a dead server, so a renamed GitHub client fails the test
            // instead of calling the real GitHub.
            services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => new UnreachableServer()));
            services.AddHttpClient(GitHubClientName).ConfigurePrimaryHttpMessageHandler(() => gitHub);
            services.AddHttpClient(DashboardTranslationSystem.ClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new NotFoundServer());
        }));

    private sealed class ReleaseListServer : HttpMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            LastRequest = request;

            string assets = string.Join(',', new[] { "", ".sha256", ".sha256.sig" }.Select(suffix =>
                $$"""{"name":"LotroPoPolsku-Setup-7.8.9.exe{{suffix}}","browser_download_url":"{{StandInInstaller}}{{suffix}}"}"""));
            string json = $$"""
                [
                  {"tag_name":"v99.0.0","draft":false,"prerelease":false,"assets":[]},
                  {"tag_name":"{{StandInTag}}","draft":false,"prerelease":false,"assets":[{{assets}}]}
                ]
                """;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}

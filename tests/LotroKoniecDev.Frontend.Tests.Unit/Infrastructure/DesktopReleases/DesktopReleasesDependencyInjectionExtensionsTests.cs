using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.DesktopReleases;

/// <summary>
/// The call to GitHub carries what GitHub needs and nothing of ours: GitHub is a third party (ADR-0067 §7), so
/// no token, no caller key and no visitor address go with it (ADR-0054).
/// </summary>
public sealed class DesktopReleasesDependencyInjectionExtensionsTests
{
    [Fact]
    public async Task AddDesktopInstallerLocator_TheLookup_SendsAUserAgentAndNothingOfOurs()
    {
        // Arrange
        using GitHubStandIn gitHub = new() { Answer = () => GitHubStandIn.ReleaseList("desktop-v0.3.0") };
        await using ServiceProvider provider = BuildProvider(gitHub);

        // Act
        Uri? installer = await provider.GetRequiredService<DesktopInstallerLocator>().FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldNotBeNull();
        HttpRequestMessage request = gitHub.LastRequest.ShouldNotBeNull();
        request.Headers.UserAgent.ToString().ShouldBe("LotroKoniecDev-Website/1.0");
        request.Headers.Authorization.ShouldBeNull();
        request.Headers.Select(header => header.Key)
            .ShouldNotContain(name => name.StartsWith("X-LOTRO", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AddDesktopInstallerLocator_GitHubFails_TheLookupAsksOnceWithNoRetry()
    {
        // Arrange: the locator bounds its own calls, so no retry handler may sit on this client.
        using GitHubStandIn gitHub = new() { Answer = () => new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable) };
        await using ServiceProvider provider = BuildProvider(gitHub);

        // Act
        Uri? installer = await provider.GetRequiredService<DesktopInstallerLocator>().FindInstallerAsync(CancellationToken.None);

        // Assert
        installer.ShouldBeNull();
        gitHub.Calls.ShouldBe(1);
    }

    private static ServiceProvider BuildProvider(GitHubStandIn gitHub)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(Substitute.For<IHostApplicationLifetime>());
        services.AddHttpClientDefaults();
        services.AddDesktopInstallerLocator();
        services.AddHttpClient(DesktopInstallerLocator.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => gitHub);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }
}

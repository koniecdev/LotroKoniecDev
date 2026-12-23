using System.Net;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Auth;

/// <summary>
/// #1578: Chromium and Firefox follow a stored redirect on Back without asking the server, which ran one
/// sign-in twice. No browser test can show it here: Chromium stores nothing from a site with a self-signed
/// certificate, and the browser stack has one. So the header is what the suite pins.
/// </summary>
public sealed class RedirectCacheHeaderTests : IClassFixture<ProductionFrontendFactory>
{
    private const string Issuer = "https://auth.staging.invalid";

    private readonly ProductionFrontendFactory _factory;

    [Theory]
    [InlineData("Production", "/dashboard")]
    [InlineData("Production", "/auth/login")]
    [InlineData("Production", "/auth/register")]
    [InlineData("Production", "/callback")]
    [InlineData("Development", "/dashboard")]
    [InlineData("Development", "/auth/login")]
    public async Task Get_ARedirectOnTheWayToTheSignIn_TellsTheBrowserNotToStoreIt(string environment, string path)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(environment);
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(path);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
    }

    /// <summary>The in-memory host has no https address, so the setting names the port the redirect goes to.</summary>
    [Fact]
    public async Task Get_APageOverPlainHttp_TellsTheBrowserNotToStoreTheRedirectToHttps()
    {
        // Arrange
        using WebApplicationFactory<Program> host = _factory.WithWebHostBuilder(
            builder => builder.UseSetting("https_port", "443"));
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.GetAsync("http://localhost/dashboard");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.TemporaryRedirect);
        response.Headers.CacheControl.ShouldNotBeNull().NoStore.ShouldBeTrue();
    }

    public RedirectCacheHeaderTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private WebApplicationFactory<Program> CreateHost(string environment)
    {
        OpenIdConnectConfiguration configuration = new()
        {
            Issuer = Issuer,
            AuthorizationEndpoint = $"{Issuer}/connect/authorize"
        };

        return _factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureTestServices(services => services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.Configuration = configuration));
        });
    }
}

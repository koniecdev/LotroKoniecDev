using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.SharedKernel.Authorization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Auth;

/// <summary>
/// The roles of a session come from the ID token of a real sign-in. The size limit of the import page reads
/// them, and its own tests build the session by hand.
/// </summary>
public sealed class SignInRoleTests : IClassFixture<ProductionFrontendFactory>, IDisposable
{
    private const string Issuer = "https://auth.staging.invalid";

    private readonly ProductionFrontendFactory _factory;
    private readonly RSA _signingRsa = RSA.Create(2048);

    [Fact]
    public async Task Callback_WithTwoRolesInTheIdToken_StoresASessionInBoth()
    {
        // Arrange
        RsaSecurityKey signingKey = new(_signingRsa) { KeyId = "test-signing-key" };
        StubSignInServer signInServer = new(signingKey, [AuthConstants.Roles.Translator, AuthConstants.Roles.Admin]);
        using WebApplicationFactory<Program> host = CreateHost(signingKey, signInServer);
        using CookieJarBrowser browser = new(host);
        using HttpResponseMessage challenge = await browser.GetAsync("/auth/login");
        Dictionary<string, string> authorizeQuery = ParseQuery(challenge.Headers.Location.ShouldNotBeNull());
        signInServer.Nonce = authorizeQuery["nonce"];

        // Act
        using HttpResponseMessage signedIn = await browser.GetAsync(
            $"/callback?code=test-code&state={Uri.EscapeDataString(authorizeQuery["state"])}");

        // Assert
        ClaimsPrincipal user = ReadSessionUser(host, signedIn);
        user.IsInRole(AuthConstants.Roles.Admin).ShouldBeTrue();
        user.IsInRole(AuthConstants.Roles.Translator).ShouldBeTrue();
        user.IsInRole(AuthConstants.Roles.Reviewer).ShouldBeFalse();
    }

    public void Dispose()
    {
        _signingRsa.Dispose();
    }

    public SignInRoleTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private WebApplicationFactory<Program> CreateHost(SecurityKey signingKey, StubSignInServer signInServer)
    {
        OpenIdConnectConfiguration configuration = new()
        {
            Issuer = Issuer,
            AuthorizationEndpoint = $"{Issuer}/connect/authorize",
            TokenEndpoint = $"{Issuer}/connect/token"
        };
        configuration.SigningKeys.Add(signingKey);

        // Registered after the app's own setup, so these win. Nothing goes to the network.
        return _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.Configuration = configuration;
                options.BackchannelHttpHandler = signInServer;
            })));
    }

    private static ClaimsPrincipal ReadSessionUser(WebApplicationFactory<Program> host, HttpResponseMessage signedIn)
    {
        string protectedTicket = CookieJarBrowser.SetCookiesOf(signedIn)
            .Single(cookie => cookie.StartsWith($"{SignedInSession.CookieName}=", StringComparison.Ordinal))
            .Split(';', 2)[0]
            .Split('=', 2)[1];

        return host.Services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme)
            .TicketDataFormat.Unprotect(protectedTicket)
            .ShouldNotBeNull()
            .Principal;
    }

    private static Dictionary<string, string> ParseQuery(Uri uri) =>
        uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));

    private sealed class StubSignInServer : HttpMessageHandler
    {
        private readonly SecurityKey _signingKey;
        private readonly string[] _roles;

        public string? Nonce { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new Dictionary<string, object?>
                {
                    ["access_token"] = "opaque-access-token",
                    ["token_type"] = "Bearer",
                    ["expires_in"] = 300,
                    ["refresh_token"] = "opaque-refresh-token",
                    ["id_token"] = MintIdToken()
                })
            });

        public StubSignInServer(SecurityKey signingKey, string[] roles)
        {
            _signingKey = signingKey;
            _roles = roles;
        }

        private string MintIdToken() =>
            new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                TokenType = "JWT",
                Issuer = Issuer,
                Audience = "lotrokoniecdev-frontend",
                Subject = new ClaimsIdentity(
                [
                    new Claim("sub", SignedInSession.Subject),
                    new Claim("nonce", Nonce ?? throw new InvalidOperationException("The sign-in did not start.")),
                    .. _roles.Select(role => new Claim("role", role))
                ]),
                IssuedAt = DateTime.UtcNow,
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.RsaSha256)
            });
    }
}

using System.Net;
using LotroKoniecDev.Frontend.Infrastructure.Auth;
using LotroKoniecDev.Frontend.Infrastructure.Auth.TokenRefresh;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.AuthSystemHttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Settings;
using LotroKoniecDev.Hateoas.Abstractions;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;

/// <summary>
/// ADR-0054: the visitor's address goes next to the environment's key. The first tests drive the handler
/// alone; the last four go through the real registrations, one per path to either API, because a handler
/// that is not wired changes nothing.
/// </summary>
public sealed class FrontendCallerDelegatingHandlerTests
{
    // Built rather than written out, so no secret scanner mistakes test data for a key.
    private static readonly string CallerKey = new('k', 40);

    // Differs from the auth API's, so a client that read the wrong settings would show it.
    private static readonly string TranslationSystemCallerKey = new('t', 40);

    private const string VisitorAddress = "203.0.113.7";
    private const string AuthBaseUrl = "https://auth.lotro.test/";
    private const string TranslationSystemBaseUrl = "https://tms.lotro.test/";

    [Fact]
    public async Task SendAsync_WithAKeyAndAVisitor_SendsBothHeaders()
    {
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) = CreateInvoker(AccessorFor(VisitorAddress), CallerKey);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl + "auth/account/data-export");
        await invoker.SendAsync(request, CancellationToken.None);

        HeaderValues(inner.LastRequest!, FrontendCallerHeaders.Key).ShouldBe([CallerKey]);
        HeaderValues(inner.LastRequest!, FrontendCallerHeaders.ClientAddress).ShouldBe([VisitorAddress]);
    }

    [Fact]
    public async Task SendAsync_WithAnIPv6Visitor_SendsTheCanonicalForm()
    {
        // The same string the auth API gets for a direct IPv6 caller, so one visitor is one bucket.
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) = CreateInvoker(AccessorFor("2001:db8::1"), CallerKey);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        HeaderValues(inner.LastRequest!, FrontendCallerHeaders.ClientAddress).ShouldBe(["2001:db8::1"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SendAsync_WithNoKeyConfigured_SendsNeitherHeader(string? callerKey)
    {
        // Without the key the API would ignore the address anyway.
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) = CreateInvoker(AccessorFor(VisitorAddress), callerKey);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        inner.LastRequest!.Headers.Contains(FrontendCallerHeaders.Key).ShouldBeFalse();
        inner.LastRequest.Headers.Contains(FrontendCallerHeaders.ClientAddress).ShouldBeFalse();
    }

    [Fact]
    public async Task SendAsync_OutsideARequest_SendsNeitherHeader()
    {
        IHttpContextAccessor accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns((HttpContext?)null);
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) = CreateInvoker(accessor, CallerKey);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        inner.LastRequest!.Headers.Contains(FrontendCallerHeaders.Key).ShouldBeFalse();
        inner.LastRequest.Headers.Contains(FrontendCallerHeaders.ClientAddress).ShouldBeFalse();
    }

    [Fact]
    public async Task SendAsync_WithNoConnectionAddress_SendsNeitherHeader()
    {
        // The key alone proves nothing without an address.
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) = CreateInvoker(AccessorFor(address: null), CallerKey);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        inner.LastRequest!.Headers.Contains(FrontendCallerHeaders.Key).ShouldBeFalse();
        inner.LastRequest.Headers.Contains(FrontendCallerHeaders.ClientAddress).ShouldBeFalse();
    }

    [Fact]
    public async Task SendAsync_WithTheBrowserSwitchedOn_SendsTheVisitorsBrowser()
    {
        // Only the auth client switches it on: the sign-in server records it in a security event (ADR-0075).
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) =
            CreateInvoker(AccessorFor(VisitorAddress, "Mozilla/5.0 (X11)"), CallerKey, forwardUserAgent: true);

        using HttpRequestMessage request = new(HttpMethod.Post, AuthBaseUrl + "auth/account/delete");
        await invoker.SendAsync(request, CancellationToken.None);

        HeaderValues(inner.LastRequest!, FrontendCallerHeaders.ClientUserAgent).ShouldBe(["Mozilla/5.0 (X11)"]);
    }

    [Fact]
    public async Task SendAsync_WithTheBrowserSwitchedOff_SendsNoBrowser()
    {
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) =
            CreateInvoker(AccessorFor(VisitorAddress, "Mozilla/5.0 (X11)"), CallerKey);

        using HttpRequestMessage request = new(HttpMethod.Get, TranslationSystemBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        inner.LastRequest!.Headers.Contains(FrontendCallerHeaders.ClientUserAgent).ShouldBeFalse();
    }

    [Theory]
    [InlineData("Mozilla/5.0 \u017B\u00F3\u0142w", "Mozilla/5.0 w")]
    [InlineData("Agent\u0009with\u0007controls", "Agentwithcontrols")]
    public async Task SendAsync_WithCharactersHttpClientRefuses_SendsOnlyPrintableAscii(string escapedUserAgent, string expected)
    {
        // HttpClient refuses non-ASCII and line breaks in a header value, and the visitor writes this one.
        string userAgent = System.Text.RegularExpressions.Regex.Unescape(escapedUserAgent);
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) =
            CreateInvoker(AccessorFor(VisitorAddress, userAgent), CallerKey, forwardUserAgent: true);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        HeaderValues(inner.LastRequest!, FrontendCallerHeaders.ClientUserAgent).ShouldBe([expected]);
    }

    [Fact]
    public async Task SendAsync_WithAVeryLongBrowser_CutsItToTheAgreedLength()
    {
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) =
            CreateInvoker(AccessorFor(VisitorAddress, new string('a', 2000)), CallerKey, forwardUserAgent: true);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        HeaderValues(inner.LastRequest!, FrontendCallerHeaders.ClientUserAgent)
            .ShouldHaveSingleItem().Length.ShouldBe(FrontendCallerHeaders.ClientUserAgentMaxLength);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\u017B\u00F3\u0142")]
    public async Task SendAsync_WithNothingPrintableInTheBrowser_SendsNoBrowser(string escapedUserAgent)
    {
        string userAgent = System.Text.RegularExpressions.Regex.Unescape(escapedUserAgent);
        (HttpMessageInvoker invoker, StubHttpMessageHandler inner) =
            CreateInvoker(AccessorFor(VisitorAddress, userAgent), CallerKey, forwardUserAgent: true);

        using HttpRequestMessage request = new(HttpMethod.Get, AuthBaseUrl);
        await invoker.SendAsync(request, CancellationToken.None);

        inner.LastRequest!.Headers.Contains(FrontendCallerHeaders.ClientUserAgent).ShouldBeFalse();
        HeaderValues(inner.LastRequest!, FrontendCallerHeaders.ClientAddress).ShouldBe([VisitorAddress]);
    }

    [Fact]
    public async Task AuthSystemClient_ThroughTheRealPipeline_SendsEachHeaderOnceEvenWhenRetried()
    {
        // The pipeline retries a server error. Two values per header would make the auth API drop the
        // address and meter the call on this container.
        RecordingHttpMessageHandler primary = new(HttpStatusCode.InternalServerError);
        await using ServiceProvider provider = BuildProvider(primary, services => services.AddHttpClients());
        IAuthSystemClient client = provider.GetRequiredService<IAuthSystemClient>();

        await client.GetApiResultAsync<object>("auth/account/data-export");

        primary.SendCount.ShouldBeGreaterThan(1);
        HeaderValues(primary.LastRequest!, FrontendCallerHeaders.Key).ShouldBe([CallerKey]);
        HeaderValues(primary.LastRequest!, FrontendCallerHeaders.ClientAddress).ShouldBe([VisitorAddress]);
    }

    [Fact]
    public async Task TranslationSystemClient_ThroughTheRealPipeline_SendsItsOwnKeyOnceEvenWhenRetried()
    {
        // #823: the TMS client carries the visitor too, with the TMS settings' key, one value per header.
        RecordingHttpMessageHandler primary = new(HttpStatusCode.InternalServerError);
        await using ServiceProvider provider = BuildProvider(primary, services => services.AddHttpClients());
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();

        await client.GetDiscoveryAsync();

        primary.SendCount.ShouldBeGreaterThan(1);
        HeaderValues(primary.LastRequest!, FrontendCallerHeaders.Key).ShouldBe([TranslationSystemCallerKey]);
        HeaderValues(primary.LastRequest!, FrontendCallerHeaders.ClientAddress).ShouldBe([VisitorAddress]);
    }

    [Fact]
    public async Task TokenEndpointClient_ThroughTheRealRegistration_SendsBothHeaders()
    {
        // The token client is wired apart from the typed account client, so it is proved apart.
        RecordingHttpMessageHandler primary = new(HttpStatusCode.OK);
        await using ServiceProvider provider = BuildProvider(primary, services =>
        {
            services.AddFrontendAuthentication();
            services.PostConfigure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                    new OpenIdConnectConfiguration { TokenEndpoint = "https://auth.lotro.test/connect/token" }));
        });
        ITokenEndpointClient client = provider.GetRequiredService<ITokenEndpointClient>();

        await client.RefreshAsync("the-refresh-token");

        HeaderValues(primary.LastRequest!, FrontendCallerHeaders.Key).ShouldBe([CallerKey]);
        HeaderValues(primary.LastRequest!, FrontendCallerHeaders.ClientAddress).ShouldBe([VisitorAddress]);
    }

    [Fact]
    public async Task OpenIdConnectBackchannel_ThroughTheRealRegistration_SendsBothHeaders()
    {
        // The OIDC back-channel: a handler set before the frontend's registration stands in for the
        // transport and must be wrapped, not replaced.
        RecordingHttpMessageHandler transport = new(HttpStatusCode.OK);
        await using ServiceProvider provider = BuildProvider(transport, services =>
        {
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = transport);
            services.AddFrontendAuthentication();
        });
        OpenIdConnectOptions options = provider
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);

        using HttpRequestMessage request = new(HttpMethod.Post, AuthBaseUrl + "connect/token");
        using HttpResponseMessage response = await options.Backchannel.SendAsync(request);

        HeaderValues(transport.LastRequest!, FrontendCallerHeaders.Key).ShouldBe([CallerKey]);
        HeaderValues(transport.LastRequest!, FrontendCallerHeaders.ClientAddress).ShouldBe([VisitorAddress]);
    }

    private static IHttpContextAccessor AccessorFor(string? address, string? userAgent = null)
    {
        DefaultHttpContext httpContext = new();
        httpContext.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);
        if (userAgent is not null)
        {
            httpContext.Request.Headers.UserAgent = userAgent;
        }

        IHttpContextAccessor accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(httpContext);
        return accessor;
    }

    private static (HttpMessageInvoker Invoker, StubHttpMessageHandler Inner) CreateInvoker(
        IHttpContextAccessor accessor,
        string? callerKey,
        bool forwardUserAgent = false)
    {
        StubHttpMessageHandler inner = StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}");
        FrontendCallerDelegatingHandler handler = new(accessor, callerKey, forwardUserAgent)
        {
            InnerHandler = inner
        };

        return (new HttpMessageInvoker(handler), inner);
    }

    /// <summary>
    /// A later ConfigurePrimaryHttpMessageHandler wins, so only the transport changes; the handlers and
    /// the pipeline stay as Program.cs wires them.
    /// </summary>
    private static ServiceProvider BuildProvider(HttpMessageHandler primary, Action<IServiceCollection> register)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(AccessorFor(VisitorAddress));
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddSingleton<IOptions<AuthSystemSettings>>(Microsoft.Extensions.Options.Options.Create(SettingsWith(CallerKey)));
        services.AddSingleton<IOptions<TranslationSystemSettings>>(Microsoft.Extensions.Options.Options.Create(
            new TranslationSystemSettings { BaseUrl = TranslationSystemBaseUrl, CallerKey = TranslationSystemCallerKey }));
        register(services);
        services.AddHttpClient<IAuthSystemClient, AuthSystemClient>()
            .ConfigurePrimaryHttpMessageHandler(() => primary);
        services.AddHttpClient<ITranslationSystemClient, TranslationSystemClient>()
            .ConfigurePrimaryHttpMessageHandler(() => primary);
        services.AddHttpClient<ITokenEndpointClient, TokenEndpointClient>()
            .ConfigurePrimaryHttpMessageHandler(() => primary);

        return services.BuildServiceProvider();
    }

    private static AuthSystemSettings SettingsWith(string? callerKey) => new()
    {
        BaseUrl = AuthBaseUrl,
        Authority = "https://auth.lotro.test",
        ClientId = "lotrokoniecdev-web",
        CallbackPath = "/callback",
        SignedOutCallbackPath = "/signout-callback-oidc",
        Scopes = ["openid", "email", "profile"],
        CallerKey = callerKey
    };

    private static string[] HeaderValues(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? values.ToArray() : [];

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private int _sendCount;

        public RecordingHttpMessageHandler(HttpStatusCode statusCode)
        {
            _statusCode = statusCode;
        }

        public int SendCount => _sendCount;

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _sendCount);
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}

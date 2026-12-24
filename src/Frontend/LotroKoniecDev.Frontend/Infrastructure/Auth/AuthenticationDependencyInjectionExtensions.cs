using System.Globalization;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth;
using LotroKoniecDev.Frontend.Infrastructure.Auth.SignOut;
using LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;
using LotroKoniecDev.Frontend.Infrastructure.Auth.TokenRefresh;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.Security;
using LotroKoniecDev.Frontend.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace LotroKoniecDev.Frontend.Infrastructure.Auth;

/// <summary>
/// Sets up this app as an OpenID Connect client: a cookie session as the default scheme, the sign-in
/// server with the authorization-code flow and PKCE, and <see cref="CookieTokenRefresher"/> on
/// <c>OnValidatePrincipal</c>.
/// </summary>
internal static partial class AuthenticationDependencyInjectionExtensions
{
    internal const string LoginPath = "/auth/login";
    internal const string RegisterPath = "/auth/register";
    internal const string LogoutPath = "/auth/logout";
    internal const string LocalSignOutPath = "/auth/local-signout";
    internal const string AccessDeniedPath = "/auth/access-denied";
    private const string ErrorPath = "/Error";

    /// <summary>
    /// A fixed local start with the "?" in it, so the return address can only ever land in the query.
    /// </summary>
    private const string LoginWithReturnUrl = LoginPath + "?returnUrl=";

    private const string LoginExpiredWithReturnUrl = "/auth/login-expired?returnUrl=";

    /// <summary>The handler gives this failure no type of its own, only this text.</summary>
    private const string CorrelationFailedMessage = "Correlation failed.";

    private const string InvalidGrantError = "invalid_grant";
    private const string LoginRequiredError = "login_required";

    /// <summary>
    /// Marks a sign-in the website started again by itself. It travels in the encrypted <c>state</c>, so the
    /// next failure of the same sign-in sees it and there is never a second restart.
    /// </summary>
    private const string RestartedSignInMark = ".restarted";

    /// <summary>
    /// Per call to the sign-in server: the login renewal and each back-channel call (#923). A renewal that
    /// times out is a temporary failure while the access token still works (ADR-0067 §3). The limit must
    /// stay above the sign-in server's 20 seconds for opening a database connection, and each renewal is
    /// sent once, with no retry. The sign-in server's <c>AuthDatabaseConnectionString</c> explains both.
    /// </summary>
    internal static readonly TimeSpan AuthServerRequestTimeout = TimeSpan.FromSeconds(30);

    extension(IServiceCollection services)
    {
        public IServiceCollection AddFrontendAuthentication()
        {
            services.AddCascadingAuthenticationState();
            services.AddAuthorizationBuilder()
                .AddPolicy(ReadOnlyForVisitorsPolicy.Name, ReadOnlyForVisitorsPolicy.Policy);
            services.AddSingleton<SignInServerDiscovery>();
            services.AddSingleton<SignInAvailability>();

            // Scoped: they hold a typed HttpClient, which a singleton would keep past the factory's
            // handler recycling.
            services.AddScoped<CookieTokenRefresher>();
            services.AddScoped<RefreshTokenRevoker>();
            services.AddScoped<SignInServerSignOut>();
            services.TryAddSingleton(TimeProvider.System);

            // The refresh grant, the revoke and the OIDC back-channel below carry the visitor's address to
            // the auth API (ADR-0054). The grant and the revoke go to addresses from the discovery
            // document, so the origin check comes first (#830, #1114). Not the OIDC handler's back-channel:
            // it has no origin check, and the refresh token is a secret (ADR-0067 decision 4).
            services.AddHttpContextAccessor();
            services.AddHttpClient<ITokenEndpointClient, TokenEndpointClient>(client =>
                    client.Timeout = AuthServerRequestTimeout)
                .AddSameOriginHandler<AuthSystemSettings>(settings => settings.BaseUrl)
                .AddFrontendCallerHandler<AuthSystemSettings>(settings => settings.CallerKey);

            services.AddAuthentication(options =>
                {
                    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                    // A challenge goes to the login route, never straight to the sign-in server. The login
                    // route checks first that the discovery document loads, so an outage shows the "login
                    // temporarily unavailable" page and not the error page (#1153).
                    options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                    options.DefaultSignOutScheme = OpenIdConnectDefaults.AuthenticationScheme;
                })
                .AddCookie(options =>
                {
                    options.Cookie.Name = ".lotrokoniecdev.auth";
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SameSite = SameSiteMode.Lax;
                    // SecurePolicy is set per environment in ConfigureCookieSecurePolicy.
                    // A fixed path keeps the sign-in and sign-out cookies matched: a cookie written under
                    // a non-root PathBase could not be deleted by /auth/logout.
                    options.Cookie.Path = "/";
                    // This cookie carries the refresh token. The auth API's
                    // OpenIddict:RefreshTokenLifetimeMinutes must stay longer than this, with a margin
                    // (#1014).
                    options.ExpireTimeSpan = TimeSpan.FromHours(8);
                    options.SlidingExpiration = true;
                    options.LoginPath = LoginPath;
                    options.LogoutPath = LogoutPath;
                    options.AccessDeniedPath = AccessDeniedPath;
                    options.Events.OnValidatePrincipal = ValidatePrincipalAsync;
                })
                .AddOpenIdConnect();

            services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
                .Configure<IHostEnvironment>(ConfigureCookieSecurePolicy);

            services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme)
                .Configure<IOptions<AuthSystemSettings>, IHttpContextAccessor>(ConfigureOpenIdConnect);

            return services;
        }
    }

    private static Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        CookieTokenRefresher refresher = context.HttpContext
            .RequestServices.GetRequiredService<CookieTokenRefresher>();
        return refresher.ValidateAsync(context);
    }

    /// <summary>
    /// Outside Development the cookie is always <c>Secure</c> (#400).
    /// <see cref="CookieSecurePolicy.SameAsRequest"/> would trust <c>X-Forwarded-Proto</c> behind the
    /// proxy, and one wrong scheme would send the cookie over plain HTTP. Development keeps it, so a local
    /// run over plain HTTP still works.
    /// </summary>
    private static void ConfigureCookieSecurePolicy(
        CookieAuthenticationOptions options,
        IHostEnvironment environment)
    {
        options.Cookie.SecurePolicy = environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
    }

    private static void ConfigureOpenIdConnect(
        OpenIdConnectOptions options,
        IOptions<AuthSystemSettings> authSystemOptions,
        IHttpContextAccessor httpContextAccessor)
    {
        AuthSystemSettings settings = authSystemOptions.Value;

        options.Authority = settings.Authority;
        options.ClientId = settings.ClientId;
        // Sent on the code exchange only, never in the browser's sign-in address (ADR-0074). The handler
        // skips only a null field, so a blank secret becomes null.
        options.ClientSecret = string.IsNullOrWhiteSpace(settings.ClientSecret) ? null : settings.ClientSecret;
        options.RequireHttpsMetadata = !settings.Authority.StartsWith(
            "http://", StringComparison.OrdinalIgnoreCase);

        options.ResponseType = OpenIdConnectResponseType.Code;
        // Not form_post: its page submits itself with an inline script, which the auth origin's CSP
        // blocks, so sign-in would stop on a blank page (#693). It would also flash a white page. A code in
        // the URL is the RFC 9700 baseline, and PKCE makes a stolen code useless. PKCE stays next to the client
        // secret: the secret proves the call comes from this server, PKCE that the code is this sign-in's.
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;
        // No userinfo call: the ID token already holds every claim the handler copies from that answer. Each
        // call to the sign-in server comes out of the visitor's 10 a minute, and tabs opened at once make one
        // trip each (ADR-0087).
        options.SaveTokens = true;
        options.MapInboundClaims = false;

        options.CallbackPath = settings.CallbackPath;
        options.SignedOutCallbackPath = settings.SignedOutCallbackPath;
        options.SignedOutRedirectUri = "/";

        options.Scope.Clear();
        foreach (string scope in settings.Scopes)
        {
            options.Scope.Add(scope);
        }

        options.TokenValidationParameters.NameClaimType = "name";
        options.TokenValidationParameters.RoleClaimType = "role";

        // Without these an OIDC failure (sign-in server down, lost correlation cookie, refused consent)
        // becomes a 500.
        options.Events.OnMessageReceived = OnMessageReceivedAsync;
        options.Events.OnRemoteFailure = OnRemoteFailureAsync;
        options.Events.OnAccessDenied = OnAccessDeniedAsync;
        options.Events.OnTokenResponseReceived = OnTokenResponseReceivedAsync;

        options.Events.OnTicketReceived = OnTicketReceivedAsync;

        // The handler's own back-channel client carries the visitor's address too (ADR-0054), and like the
        // typed clients it follows no redirect (#899) and keeps no cookies (#924). A handler set earlier is
        // wrapped, never replaced, with redirects and cookies switched off (#922); one set after this
        // Configure replaces the chain, which only tests do. An unknown charset name is dropped first (#972).
        HttpMessageHandler innerHandler =
            options.BackchannelHttpHandler ?? HttpClientsDependencyInjectionExtensions.CreatePrimaryHandler();
        HttpClientsDependencyInjectionExtensions.SwitchOffRedirectsAndCookies(innerHandler);
        options.BackchannelHttpHandler = new UnknownCharsetDelegatingHandler
        {
            InnerHandler = new FrontendCallerDelegatingHandler(httpContextAccessor, settings.CallerKey)
            {
                InnerHandler = innerHandler
            }
        };
        options.BackchannelTimeout = AuthServerRequestTimeout;
    }

    /// <summary>
    /// <c>login_required</c> is the normal answer to a silent sign-in when the sign-in server no longer
    /// knows the visitor (ADR-0087). It is answered here, before the handler checks the return, because
    /// the handler logs every error answer as an error. Those checks protect a sign-in, and there is none:
    /// the visitor only goes to a page of this site.
    /// </summary>
    private static Task OnMessageReceivedAsync(MessageReceivedContext context)
    {
        if (!SilentSignInMark.IsOn(context.Properties) || context.ProtocolMessage.Error != LoginRequiredError)
        {
            return Task.CompletedTask;
        }

        ILogger logger = context.HttpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(AuthenticationDependencyInjectionExtensions).FullName!);
        LogSilentSignInRefused(logger);

        ForgetARememberedSignInOfASpeculativeLoad(context.HttpContext);
        context.Response.Redirect(WantedPageOf(context.Properties));
        context.HandleResponse();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Each failure is one of three kinds (#1578, ADR-0087).
    /// <para>
    /// A lost or stale sign-in: the correlation or nonce cookie is gone, the <c>state</c> is missing or
    /// unreadable, the request is no sign-in answer at all (a HEAD, a POST with no form, a token in the
    /// query), or the sign-in server no longer accepts the code.
    /// </para>
    /// <para>
    /// A real failure, which ends on the error page: any other error answer of the sign-in server, a return
    /// with no code, a failed token or ID token step, a token answer that
    /// <see cref="OnTokenResponseReceivedAsync"/> refuses, and a form that cannot be read.
    /// </para>
    /// <para>
    /// A silent sign-in that failed, whatever the reason. The visitor did not ask for it, so they get the
    /// page they wanted, with no error and no new sign-in. A <c>state</c> nobody can read does not say that
    /// the sign-in was silent, so it counts as a lost one.
    /// </para>
    /// </summary>
    private static async Task OnRemoteFailureAsync(RemoteFailureContext context)
    {
        RemoteFailureOutcome outcome = RemoteFailureOutcome.None;
        try
        {
            outcome = await AnswerRemoteFailureAsync(context);
            context.HandleResponse();
        }
        finally
        {
            ILogger logger = context.HttpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(AuthenticationDependencyInjectionExtensions).FullName!);
            LogOidcRemoteFailure(logger, context.Failure?.Message, outcome, context.Failure);
        }
    }

    private static async Task<RemoteFailureOutcome> AnswerRemoteFailureAsync(RemoteFailureContext context)
    {
        HttpContext httpContext = context.HttpContext;
        string returnUrl = WantedPageOf(context.Properties);

        if (SilentSignInMark.IsOn(context.Properties))
        {
            ForgetARememberedSignInOfASpeculativeLoad(httpContext);
            context.Response.Redirect(returnUrl);
            return RemoteFailureOutcome.WantedPageAfterASilentSignIn;
        }

        bool isLostSignIn = IsLostSignIn(context);

        if (isLostSignIn)
        {
            AuthenticateResult session =
                await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (session.Succeeded)
            {
                context.Response.Redirect(returnUrl);
                return RemoteFailureOutcome.WantedPage;
            }
        }

        // With no copy of the discovery document, the login route shows the "login temporarily unavailable"
        // page, and a reload there starts the sign-in again (#1153). The restart below needs the copy too.
        SignInAvailability signInAvailability = httpContext.RequestServices.GetRequiredService<SignInAvailability>();
        if (!await signInAvailability.CanRedirectToSignInAsync(httpContext.RequestAborted))
        {
            context.Response.Redirect(LoginWithReturnUrl + Uri.EscapeDataString(returnUrl));
            return RemoteFailureOutcome.LoginUnavailable;
        }

        if (!isLostSignIn)
        {
            context.Response.Redirect(ErrorPath);
            return RemoteFailureOutcome.ErrorPage;
        }

        if (context.Properties is { } properties && !properties.Items.ContainsKey(RestartedSignInMark))
        {
            // New properties, because the old ones still hold the first sign-in's PKCE verifier. The mark is
            // why this does not go through the login route: there it would have to be a public parameter.
            AuthenticationProperties restart = new() { RedirectUri = returnUrl };
            restart.Items[RestartedSignInMark] = bool.TrueString;
            await httpContext.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, restart);
            return RemoteFailureOutcome.Restarted;
        }

        context.Response.Redirect(LoginExpiredWithReturnUrl + Uri.EscapeDataString(returnUrl));
        return RemoteFailureOutcome.LoginExpiredPage;
    }

    private static string WantedPageOf(AuthenticationProperties? properties) =>
        LocalReturnUrl.Sanitize(properties?.RedirectUri) ?? "/";

    /// <summary>
    /// A page loaded ahead of time kept the cookie on its way out, so without this the wanted page would
    /// start the next silent sign-in, and so on. In every other case the cookie is gone already, and one
    /// that is here belongs to a sign-in another tab has just finished.
    /// </summary>
    private static void ForgetARememberedSignInOfASpeculativeLoad(HttpContext httpContext)
    {
        if (SpeculativeLoad.Is(httpContext.Request))
        {
            RememberedSignInCookie.Delete(httpContext);
        }
    }

    /// <summary>
    /// The handler sets no <c>Properties</c> when it could not read a <c>state</c>.
    /// </summary>
    private static bool IsLostSignIn(RemoteFailureContext context) => context.Failure switch
    {
        AuthenticationFailureException failure =>
            context.Properties is null || failure.Message == CorrelationFailedMessage,
        OpenIdConnectProtocolInvalidNonceException => true,
        OpenIdConnectProtocolException failure => failure.Data["error"] is InvalidGrantError,
        _ => false
    };

    /// <summary>
    /// The first sign-in holds the token answer to the rules the renewal uses (#1026). Otherwise the
    /// handler would store a blank access token, or no expiry, and the renewal would never run. A failure
    /// here goes through <see cref="OnRemoteFailureAsync"/>, which logs the reason. It carries the protocol
    /// exception, because a plain text there looks the same as an unreadable <c>state</c>.
    /// </summary>
    private static Task OnTokenResponseReceivedAsync(TokenResponseReceivedContext context)
    {
        OpenIdConnectMessage answer = context.TokenEndpointResponse;

        if (!TokenRules.IsUsable(answer.AccessToken))
        {
            context.Fail(new OpenIdConnectProtocolException(
                "The sign-in token answer has a missing, empty or blank access_token."));
            return Task.CompletedTask;
        }

        int? expiresInSeconds = TokenRules.ParseLifetime(answer.ExpiresIn);
        if (!TokenRules.IsPositiveLifetime(expiresInSeconds))
        {
            context.Fail(new OpenIdConnectProtocolException(
                "The sign-in token answer has a missing, unreadable or non-positive expires_in. expires_in: "
                + (expiresInSeconds?.ToString(CultureInfo.InvariantCulture) ?? "missing or unreadable")));
            return Task.CompletedTask;
        }

        // The handler would store a blank refresh token. A missing one is allowed: OAuth makes it optional.
        if (!string.IsNullOrEmpty(answer.RefreshToken) && !TokenRules.IsUsable(answer.RefreshToken))
        {
            context.Fail(new OpenIdConnectProtocolException("The sign-in token answer has a blank refresh_token."));
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// <c>SaveTokens</c> stores only <c>expires_at</c>, so the first token gets its refresh time here
    /// (#1025). The clock is the one the handler used for <c>expires_at</c>.
    /// </summary>
    private static Task OnTicketReceivedAsync(TicketReceivedContext context)
    {
        if (context.Properties is { } properties
            && AccessTokenRefreshSchedule.TryGetMoment(
                properties, AccessTokenRefreshSchedule.ExpiresAtName, out DateTimeOffset expiresAt))
        {
            TimeProvider timeProvider = context.Options.TimeProvider ?? TimeProvider.System;
            AccessTokenRefreshSchedule.Schedule(properties, timeProvider.GetUtcNow(), expiresAt);
        }

        RememberTheSignIn(context);
        return Task.CompletedTask;
    }

    /// <summary>The cookie follows the last sign-in, so one with "Zapamiętaj mnie" unticked removes it.</summary>
    private static void RememberTheSignIn(TicketReceivedContext context)
    {
        if (context.Principal is { } user && user.HasClaim(claim => claim.Type == IdTokenClaimTypes.RememberedSignIn))
        {
            RememberedSignInCookie.Write(context.HttpContext);
            return;
        }

        RememberedSignInCookie.Delete(context.HttpContext);
    }

    private static Task OnAccessDeniedAsync(AccessDeniedContext context)
    {
        ILogger logger = context.HttpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(AuthenticationDependencyInjectionExtensions).FullName!);
        LogOidcAccessDenied(logger);

        context.Response.Redirect(AccessDeniedPath);
        context.HandleResponse();
        return Task.CompletedTask;
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "OIDC remote failure: {FailureMessage} Visitor outcome: {Outcome}")]
    private static partial void LogOidcRemoteFailure(
        ILogger logger,
        string? failureMessage,
        RemoteFailureOutcome outcome,
        Exception? exception);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "OIDC access denied by identity provider.")]
    private static partial void LogOidcAccessDenied(ILogger logger);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "The sign-in server no longer knows a returning visitor, so the wanted page is shown signed out.")]
    private static partial void LogSilentSignInRefused(ILogger logger);

    /// <summary>What the visitor of a failed sign-in return got.</summary>
    private enum RemoteFailureOutcome
    {
        /// <summary>Nothing yet: the browser left, or the answer itself failed.</summary>
        None,
        WantedPage,
        LoginUnavailable,
        ErrorPage,
        Restarted,
        LoginExpiredPage,
        WantedPageAfterASilentSignIn
    }
}

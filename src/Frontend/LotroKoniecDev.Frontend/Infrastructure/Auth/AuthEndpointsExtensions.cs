using LotroKoniecDev.Frontend.Infrastructure.Auth.SignOut;
using LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;
using LotroKoniecDev.Frontend.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace LotroKoniecDev.Frontend.Infrastructure.Auth;

internal static class AuthEndpointsExtensions
{
    private const string IdTokenName = "id_token";
    private const string RefreshTokenName = "refresh_token";

    extension(IEndpointRouteBuilder endpoints)
    {
        public IEndpointRouteBuilder MapAuthEndpoints()
        {
            // Every page that needs a login sends the visitor here, so a login here would loop.
            endpoints.MapGet(
                AuthenticationDependencyInjectionExtensions.LoginPath,
                LoginAsync)
                .AllowAnonymous();

            endpoints.MapGet(
                AuthenticationDependencyInjectionExtensions.RegisterPath,
                RegisterAsync)
                .AllowAnonymous();

            endpoints.MapPost(
                AuthenticationDependencyInjectionExtensions.LogoutPath,
                LogoutAsync);

            endpoints.MapPost(
                AuthenticationDependencyInjectionExtensions.LocalSignOutPath,
                LocalSignOutAsync);

            return endpoints;
        }
    }

    /// <summary>
    /// Internal so a unit test can call it without a web host. With no copy of the discovery document
    /// and the sign-in server down, the challenge cannot build its redirect, so the route answers 503 and
    /// the status-code pages show "login temporarily unavailable" (#311). With a copy, the visitor is
    /// still sent on (#1208).
    /// </summary>
    internal static Task<IResult> LoginAsync(
        HttpContext context,
        string? returnUrl,
        SignInAvailability signInAvailability) =>
        ChallengeAsync(context, returnUrl, signInAvailability, prompt: null);

    /// <summary>
    /// The login with the standard <c>prompt=create</c>, so the sign-in server opens its sign-up form
    /// (#1575). After sign-up the visitor comes back through the same sign-in.
    /// </summary>
    internal static Task<IResult> RegisterAsync(
        HttpContext context,
        string? returnUrl,
        SignInAvailability signInAvailability) =>
        ChallengeAsync(context, returnUrl, signInAvailability, OpenIdConnectPrompt.Create);

    /// <summary>
    /// A sign-out with no end-session round trip, for when the session at the auth server is already gone,
    /// such as right after an account deletion was scheduled. It ends on the given local page instead of
    /// the home page. The auth server's own revoke is best effort, so the website revokes its refresh
    /// token too (#1027).
    /// </summary>
    internal static async Task<IResult> LocalSignOutAsync(
        HttpContext context,
        string? returnUrl,
        RefreshTokenRevoker refreshTokenRevoker)
    {
        AuthenticateResult authentication =
            await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        string? refreshToken = authentication.Properties?.GetTokenValue(RefreshTokenName);

        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        RememberedSignInCookie.Delete(context);
        await refreshTokenRevoker.RevokeAsync(refreshToken);

        string redirect = LocalReturnUrl.Sanitize(returnUrl) ?? "/";
        return Results.Redirect(redirect);
    }

    /// <summary>
    /// Internal so a unit test can call it without a web host. The cookies go first, so the session ends
    /// here, and no silent sign-in brings it back, whatever the sign-in server does.
    /// </summary>
    internal static async Task<IResult> LogoutAsync(
        HttpContext context,
        SignInServerSignOut signInServerSignOut)
    {
        AuthenticateResult authentication =
            await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        string? idToken = authentication.Properties?.GetTokenValue(IdTokenName);
        string? refreshToken = authentication.Properties?.GetTokenValue(RefreshTokenName);

        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        RememberedSignInCookie.Delete(context);

        string redirect = await signInServerSignOut.EndSessionAsync(
            idToken,
            refreshToken,
            postLogoutRedirectUri: $"{context.Request.Scheme}://{context.Request.Host}");
        return Results.Redirect(redirect);
    }

    private static async Task<IResult> ChallengeAsync(
        HttpContext context,
        string? returnUrl,
        SignInAvailability signInAvailability,
        string? prompt)
    {
        // Before the check below, so one click asks the sign-in server once: the full page load comes back here.
        if (ScriptNavigation.Is(context.Request))
        {
            ScriptNavigation.AnswerWithAFullPageLoad(context);
            return Results.Empty;
        }

        string redirectUri = LocalReturnUrl.Sanitize(returnUrl) ?? "/";

        if (!await signInAvailability.CanRedirectToSignInAsync(context.RequestAborted))
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Challenge(
            new OpenIdConnectChallengeProperties { RedirectUri = redirectUri, Prompt = prompt },
            [OpenIdConnectDefaults.AuthenticationScheme]);
    }
}

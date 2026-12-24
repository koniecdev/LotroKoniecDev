namespace LotroKoniecDev.AuthSystem.Contracts.Features.Auth;

/// <summary>
/// What the sign-in server and the website agree on about a sign-in with "Zapamiętaj mnie" ticked
/// (ADR-0087).
/// </summary>
public static class RememberedSignIn
{
    /// <summary>
    /// The ID token's claim that says the server remembers this browser. It is there only for a remembered
    /// sign-in, so a reader checks that it is present, not its value.
    /// </summary>
    public const string ClaimType = "remembered_sign_in";

    /// <summary>
    /// How long the server remembers a browser after each use, and how long the website's own cookie says
    /// so. The privacy policy names the same number.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);
}

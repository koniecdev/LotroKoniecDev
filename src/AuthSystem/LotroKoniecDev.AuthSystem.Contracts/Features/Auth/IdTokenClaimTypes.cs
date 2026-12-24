namespace LotroKoniecDev.AuthSystem.Contracts.Features.Auth;

/// <summary>
/// The sign-in server's own claims in the ID token, next to the standard ones.
/// </summary>
public static class IdTokenClaimTypes
{
    /// <summary>
    /// Tells the website that the sign-in server remembers this browser for weeks (ADR-0087). It is there
    /// only when the user ticked "Zapamiętaj mnie", so a reader checks that it is present, not its value.
    /// </summary>
    public const string RememberedSignIn = "remembered_sign_in";
}

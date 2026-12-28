namespace LotroKoniecDev.AuthSystem.Contracts.Common;

/// <summary>
/// The sign-in server reads no more than this, and the website sends no more, so the two ends cannot
/// disagree.
/// </summary>
public static class AuthSystemApiLimits
{
    /// <summary>In bytes (1 MB). Every form and every call here holds only a few short fields.</summary>
    public const long MaxRequestBodyBytes = 1024 * 1024;
}

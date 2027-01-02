namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <summary>
/// The one implementation behind the reset-password page and its API endpoint (#862). It writes no log
/// line, because the two log different lines on the same branch.
/// </summary>
internal interface IPasswordResetService
{
    /// <summary>
    /// <paramref name="answer"/> runs inside the time floor, so a log line that only a real account causes
    /// does not change the time of the answer (ADR-0059). No cancellation token: a browser that goes away
    /// must not leave a new password with the old sessions alive (#872).
    /// </summary>
    Task<TAnswer> ResetAsync<TAnswer>(
        string email,
        string token,
        string newPassword,
        Func<PasswordResetOutcome, TAnswer> answer);
}

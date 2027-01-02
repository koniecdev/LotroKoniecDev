namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <summary>
/// The one implementation behind the forgot-password page and its API endpoint (#862). It writes no log
/// line, because the two log different lines on the same branch.
/// </summary>
internal interface IPasswordResetRequestService
{
    /// <summary>
    /// <paramref name="answer"/> runs inside the time floor, so a log line that only a real account causes
    /// does not change the time of the answer (ADR-0059). The caller must answer the same on every branch.
    /// </summary>
    Task<TAnswer> RequestAsync<TAnswer>(
        string email,
        Func<PasswordResetRequestOutcome, TAnswer> answer,
        CancellationToken cancellationToken);
}

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <summary>
/// The one implementation behind the confirm-email page and its API endpoint (#862). It writes no log
/// line, because the two log different lines on the same branch.
/// </summary>
internal interface IEmailConfirmationService
{
    /// <summary>
    /// <paramref name="answer"/> runs inside the time floor, as in the two password-reset services.
    /// </summary>
    Task<TAnswer> ConfirmAsync<TAnswer>(
        string email,
        string token,
        Func<EmailConfirmationOutcome, TAnswer> answer);
}

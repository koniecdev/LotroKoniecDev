using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;

namespace LotroKoniecDev.AuthSystem.API.Pages.Account;

[EnableRateLimiting("auth-endpoint-limit")]
internal sealed partial class ConfirmEmailModel : PageModel
{
    /// <summary>
    /// The same words for an unknown address and any link that does not verify. The last sentence is for
    /// the owner of an active account who opens an old link (ADR-0059 §7).
    /// </summary>
    private const string InvalidOrExpiredLinkMessage =
        "Link potwierdzający jest nieprawidłowy lub wygasł. Jeśli Twoje konto jest już aktywne, po prostu się zaloguj.";

    private const string InvalidLinkTitle = "Link wygasł lub jest nieprawidłowy";

    private const string ConfirmationFailedTitle = "Nie udało się potwierdzić adresu";

    private const string ConfirmationFailedMessage =
        "Otwórz link z wiadomości jeszcze raz. Jeśli błąd się powtórzy, napisz do nas.";

    private readonly IEmailConfirmationService _emailConfirmationService;
    private readonly ILogger<ConfirmEmailModel> _logger;

    public string Email { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    public bool IsCompleted { get; set; }

    /// <summary>
    /// The link verified and Identity refused for another reason, so the page must not call it dead (#869).
    /// </summary>
    public bool LinkWasGood { get; set; }

    public string ErrorTitle => LinkWasGood ? ConfirmationFailedTitle : InvalidLinkTitle;

    public string? ErrorMessage { get; set; }

    public ConfirmEmailModel(
        IEmailConfirmationService emailConfirmationService,
        ILogger<ConfirmEmailModel> logger)
    {
        _emailConfirmationService = emailConfirmationService;
        _logger = logger;
    }

    public async Task<IActionResult> OnGet(string? email = null, string? token = null)
    {
        Email = email ?? string.Empty;
        Token = token ?? string.Empty;

        if (string.IsNullOrWhiteSpace(Email) || string.IsNullOrWhiteSpace(Token))
        {
            ErrorMessage = "Link potwierdzający jest nieprawidłowy.";
            return Page();
        }

        return await _emailConfirmationService.ConfirmAsync(Email, Token, Answer);
    }

    private PageResult Answer(EmailConfirmationOutcome outcome)
    {
        switch (outcome)
        {
            case { Status: EmailConfirmationStatus.Confirmed, UserId: { } userId }:
                LogEmailConfirmedViaUi(_logger, userId);
                IsCompleted = true;
                return Page();

            // The success page names the account, so it needs the mailed token too (ADR-0059 §7).
            case { Status: EmailConfirmationStatus.AlreadyConfirmed }:
                IsCompleted = true;
                return Page();

            case { Status: EmailConfirmationStatus.InvalidLink }:
                ErrorMessage = InvalidOrExpiredLinkMessage;
                return Page();

            // Identity's text is English, so the page never prints it; the log keeps the codes (#1076).
            case { Status: EmailConfirmationStatus.Refused, UserId: { } userId, Errors: { } errors }:
                LogEmailConfirmationFailedViaUi(_logger, userId, string.Join(", ", errors.Select(error => error.Code)));
                LinkWasGood = true;
                ErrorMessage = ConfirmationFailedMessage;
                return Page();

            default:
                throw new UnreachableException($"An e-mail confirmation has no answer for '{outcome.Status}'.");
        }
    }

    [LoggerMessage(EventId = EventIds.EmailConfirmationFailed, Level = LogLevel.Warning, Message = "Email confirmation failed via UI for user {UserId}. Error codes: {ErrorCodes}")]
    private static partial void LogEmailConfirmationFailedViaUi(ILogger logger, Guid userId, string errorCodes);

    [LoggerMessage(EventId = EventIds.EmailConfirmedViaUi, Level = LogLevel.Information, Message = "Email confirmed via UI for user {UserId}.")]
    private static partial void LogEmailConfirmedViaUi(ILogger logger, Guid userId);
}

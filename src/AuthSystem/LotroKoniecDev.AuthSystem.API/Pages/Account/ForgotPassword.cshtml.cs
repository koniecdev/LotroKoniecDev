using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;

namespace LotroKoniecDev.AuthSystem.API.Pages.Account;

/// <summary>
/// The page mails whatever address the caller types, so it shares the API twin's strict budget instead
/// of the default page limit.
/// </summary>
[EnableRateLimiting("forgot-password-limit")]
internal sealed partial class ForgotPasswordModel : PageModel
{
    private readonly IPasswordResetRequestService _passwordResetRequestService;
    private readonly ILogger<ForgotPasswordModel> _logger;

    public ForgotPasswordModel(
        IPasswordResetRequestService passwordResetRequestService,
        ILogger<ForgotPasswordModel> logger)
    {
        _passwordResetRequestService = passwordResetRequestService;
        _logger = logger;
    }

    [BindProperty]
    public string Email { get; set; } = string.Empty;

    public bool IsSubmitted { get; set; }

    public void OnGet()
    {
        IsSubmitted = false;
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (string.IsNullOrWhiteSpace(Email))
        {
            ModelState.AddModelError(string.Empty, "Adres email jest wymagany.");
            return Page();
        }

        return await _passwordResetRequestService.RequestAsync(Email, Answer, HttpContext.RequestAborted);
    }

    /// <summary>
    /// Success on every branch, so nobody can learn which e-mails are registered.
    /// </summary>
    private PageResult Answer(PasswordResetRequestOutcome outcome)
    {
        switch (outcome)
        {
            case { Status: PasswordResetRequestStatus.Queued, UserId: { } userId }:
                LogPasswordResetRequestQueued(_logger, userId);
                break;

            case { Status: PasswordResetRequestStatus.Throttled }:
                LogPasswordResetThrottled(_logger, Email.MaskEmail());
                break;
        }

        IsSubmitted = true;
        return Page();
    }

    [LoggerMessage(EventId = EventIds.PasswordResetRequestQueued, Level = LogLevel.Information, Message = "Password reset request queued for user {UserId}")]
    private static partial void LogPasswordResetRequestQueued(ILogger logger, Guid userId);

    [LoggerMessage(EventId = EventIds.PasswordResetRequestThrottled, Level = LogLevel.Warning, Message = "Password reset request throttled for {Email}: the send budget is spent")]
    private static partial void LogPasswordResetThrottled(ILogger logger, string email);
}

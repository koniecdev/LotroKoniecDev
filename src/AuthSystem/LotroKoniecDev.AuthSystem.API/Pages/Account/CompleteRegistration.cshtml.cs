using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Pages.Account;

/// <summary>
/// The page behind the "finish registration" mail: the username, the password and then the account
/// (ADR-0093). A GET only shows the form, so a mail scanner that opens the link creates nothing.
/// </summary>
/// <remarks>
/// A GET reads the database, so the page counts GETs too, like the other pages behind a mailed link.
/// </remarks>
[EnableRateLimiting("auth-endpoint-limit")]
internal sealed partial class CompleteRegistrationModel : PageModel
{
    private readonly IRegistrationLinkService _registrationLinkService;
    private readonly ICommandHandler<CompleteRegistration.Command, Result> _handler;

    [BindProperty]
    public string Token { get; set; } = string.Empty;

    [BindProperty]
    public string Username { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    [BindProperty]
    public string ConfirmPassword { get; set; } = string.Empty;

    /// <summary>
    /// From the link, never from the form: nobody may pick another address here.
    /// </summary>
    public string Email { get; private set; } = string.Empty;

    public RegistrationLinkStatus LinkStatus { get; private set; }

    public bool IsCompleted { get; private set; }

    public string? ErrorMessage { get; private set; }

    public async Task OnGetAsync(string? token, CancellationToken cancellationToken)
    {
        Token = token ?? string.Empty;
        await ReadLinkAsync(cancellationToken);
    }

    /// <summary>
    /// A good POST redirects here, so a reload never sends the form again (#1877). Anybody can open this
    /// URL, so it prints nothing about any account.
    /// </summary>
    public void OnGetDone()
    {
        IsCompleted = true;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // First, so a second send of a used link never gets a message about the name or the password.
        await ReadLinkAsync(cancellationToken);
        if (LinkStatus is not RegistrationLinkStatus.Usable)
        {
            return Page();
        }

        if (FindFieldError() is { } fieldError)
        {
            ErrorMessage = fieldError;
            return Page();
        }

        CompleteRegistration.Command command = new(Token, Username.Trim(), Password);

        Result result = await _handler.Handle(command, cancellationToken);
        if (result.IsFailure)
        {
            ShowRefusal(result.Error);
            return Page();
        }

        return RedirectToPage("/Account/CompleteRegistration", "Done");
    }

    public CompleteRegistrationModel(
        IRegistrationLinkService registrationLinkService,
        ICommandHandler<CompleteRegistration.Command, Result> handler)
    {
        _registrationLinkService = registrationLinkService;
        _handler = handler;
    }

    private async Task ReadLinkAsync(CancellationToken cancellationToken)
    {
        RegistrationLinkCheck check = await _registrationLinkService.CheckAsync(Token, cancellationToken);
        LinkStatus = check.Status;
        Email = check.Link?.Email ?? string.Empty;
    }

    /// <summary>
    /// A copy of the username rules in <c>CompleteRegistration.CommandValidator</c>, only for the messages:
    /// otherwise a bad name would get the general one, which talks about the password.
    /// </summary>
    private string? FindFieldError()
    {
        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            return "Wszystkie pola są wymagane.";
        }

        if (!UsernameRegex().IsMatch(Username.Trim()))
        {
            return "Nazwa użytkownika może zawierać tylko litery i cyfry, bez spacji.";
        }

        if (Username.Trim().Length > UsernameConstants.MaxLength)
        {
            return $"Nazwa użytkownika może mieć co najwyżej {UsernameConstants.MaxLength} znaków.";
        }

        return Password != ConfirmPassword ? "Hasła nie są identyczne." : null;
    }

    private void ShowRefusal(Error error)
    {
        switch (error.Code)
        {
            case "Auth.InvalidRegistrationToken":
                LinkStatus = RegistrationLinkStatus.Invalid;
                break;
            case "Auth.UserAlreadyExistsByEmail":
                LinkStatus = RegistrationLinkStatus.AddressUnavailable;
                break;
            case "Auth.UserAlreadyExistsByUsername":
                ErrorMessage = "Ta nazwa użytkownika jest już zajęta. Wybierz inną.";
                break;
            case "Auth.PasswordFoundInBreaches":
                ErrorMessage = "To hasło pojawiło się w wyciekach danych, wybierz inne.";
                break;
            default:
                ErrorMessage = "Upewnij się, że hasło spełnia wymagania, i spróbuj ponownie.";
                break;
        }
    }

    [GeneratedRegex(UsernameConstants.RegexPattern)]
    private static partial Regex UsernameRegex();
}

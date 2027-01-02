using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Settings;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Pages.Account;

/// <summary>
/// Only the address and the consents. The username and the password come on <see cref="CompleteRegistrationModel"/>,
/// behind the mailed link (ADR-0093).
/// </summary>
internal sealed class RegisterModel : PageModel
{
    /// <summary>
    /// The frontend's terms-of-service route: a rename there has to be repeated here.
    /// </summary>
    private const string TermsOfServicePath = "/regulamin";

    private readonly ICommandHandler<RequestRegistration.Command, Result> _requestRegistrationHandler;
    private readonly IOptions<OpenIddictSettings> _openIddictSettings;

    [BindProperty]
    public string Email { get; set; } = string.Empty;

    [BindProperty]
    public bool AcceptedPrivacyPolicy { get; set; }

    [BindProperty]
    public bool AcceptedTermsOfService { get; set; }

    public bool IsSubmitted { get; set; }

    /// <summary>
    /// Null when the web client is not configured, and the page then shows the consent text without a link.
    /// </summary>
    public string? TermsOfServiceUrl =>
        FrontendUrl.For(_openIddictSettings.Value.WebClient, TermsOfServicePath);

    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Usually the <c>/connect/authorize</c> URL the user came from, passed on to the login link shown
    /// after the form is sent. Printed only after <see cref="LocalReturnUrl.Sanitize"/> accepts it.
    /// </summary>
    public string? ReturnUrl { get; set; }

    public void OnGet(string? returnUrl = null)
    {
        ReturnUrl = LocalReturnUrl.Sanitize(returnUrl);
    }

    /// <summary>
    /// A good POST redirects here, so a reload sends nothing again (#1877). Anybody can open this URL, so it
    /// prints no address.
    /// </summary>
    public void OnGetDone(string? returnUrl = null)
    {
        ReturnUrl = LocalReturnUrl.Sanitize(returnUrl);
        IsSubmitted = true;
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl, CancellationToken cancellationToken)
    {
        ReturnUrl = LocalReturnUrl.Sanitize(returnUrl);

        if (string.IsNullOrWhiteSpace(Email))
        {
            ErrorMessage = "Podaj adres e-mail.";
            return Page();
        }

        if (!AcceptedPrivacyPolicy)
        {
            ErrorMessage = "Musisz zaakceptować politykę prywatności, aby założyć konto.";
            return Page();
        }

        if (!AcceptedTermsOfService)
        {
            ErrorMessage = "Musisz zaakceptować regulamin serwisu, aby założyć konto.";
            return Page();
        }

        RequestRegistration.Command command = new(Email.Trim(), AcceptedPrivacyPolicy, AcceptedTermsOfService);

        Result result = await _requestRegistrationHandler.Handle(command, cancellationToken);

        if (result.IsFailure)
        {
            ErrorMessage = MapErrorToMessage(result.Error);
            return Page();
        }

        return RedirectToPage("/Account/Register", "Done", new { returnUrl = ReturnUrl });
    }

    public RegisterModel(
        ICommandHandler<RequestRegistration.Command, Result> requestRegistrationHandler,
        IOptions<OpenIddictSettings> openIddictSettings)
    {
        _requestRegistrationHandler = requestRegistrationHandler;
        _openIddictSettings = openIddictSettings;
    }

    private static string MapErrorToMessage(Error error)
    {
        return error.Code switch
        {
            "Auth.RegistrationMailboxThrottled" =>
                "Na tę skrzynkę pocztową było ostatnio zbyt wiele prób rejestracji. Odczekaj kwadrans i spróbuj ponownie.",
            _ =>
                "Sprawdź, czy adres e-mail jest poprawny, i spróbuj ponownie."
        };
    }
}

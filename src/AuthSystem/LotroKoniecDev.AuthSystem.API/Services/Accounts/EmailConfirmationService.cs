using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <inheritdoc />
internal sealed class EmailConfirmationService : IEmailConfirmationService
{
    /// <summary>
    /// Lets every path verify exactly one hash.
    /// </summary>
    private static readonly string DummyPasswordHash =
        new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), "DummyP@ssw0rd!");

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IResponseTimeFloor _responseTimeFloor;

    public async Task<TAnswer> ConfirmAsync<TAnswer>(
        string email,
        string token,
        Func<EmailConfirmationOutcome, TAnswer> answer)
    {
        // The branches differ in cost: a wrong token fails at a cheap check, and a confirmed address
        // checks only the token (ADR-0059).
        return await _responseTimeFloor.HoldAsync(
            ResponseTimeFloors.AccountLookup,
            async () => answer(await ConfirmEmailAsync(email, token)));
    }

    public EmailConfirmationService(
        UserManager<ApplicationUser> userManager,
        IResponseTimeFloor responseTimeFloor)
    {
        _userManager = userManager;
        _responseTimeFloor = responseTimeFloor;
    }

    private async Task<EmailConfirmationOutcome> ConfirmEmailAsync(string email, string token)
    {
        ApplicationUser? user = await _userManager.FindByEmailAsync(email);

        // The dummy hash runs on every path: the second layer under the floor (ADR-0059 §5).
        _ = _userManager.PasswordHasher.VerifyHashedPassword(
            new ApplicationUser(), DummyPasswordHash, "DummyP@ssw0rd!");

        if (user is null)
        {
            return new EmailConfirmationOutcome(EmailConfirmationStatus.InvalidLink);
        }

        if (user.EmailConfirmed)
        {
            // Confirming does not change the stamp, so the owner's second click still has a good token.
            bool tokenValid = await _userManager.VerifyUserTokenAsync(
                user,
                _userManager.Options.Tokens.EmailConfirmationTokenProvider,
                UserManager<ApplicationUser>.ConfirmEmailTokenPurpose,
                token);

            return tokenValid
                ? new EmailConfirmationOutcome(EmailConfirmationStatus.AlreadyConfirmed, user.Id)
                : new EmailConfirmationOutcome(EmailConfirmationStatus.InvalidLink);
        }

        IdentityResult result = await _userManager.ConfirmEmailAsync(user, token);

        if (result.Succeeded)
        {
            return new EmailConfirmationOutcome(EmailConfirmationStatus.Confirmed, user.Id);
        }

        return result.Errors.Any(error => error.Code is "InvalidToken")
            ? new EmailConfirmationOutcome(EmailConfirmationStatus.InvalidLink)
            : new EmailConfirmationOutcome(EmailConfirmationStatus.Refused, user.Id, result.Errors.ToList());
    }
}

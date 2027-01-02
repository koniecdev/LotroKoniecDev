using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Services.Sessions;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <inheritdoc />
internal sealed class PasswordResetService : IPasswordResetService
{
    /// <summary>
    /// Lets every path verify exactly one hash.
    /// </summary>
    private static readonly string DummyPasswordHash =
        new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), "DummyP@ssw0rd!");

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IUserSessionRevoker _sessionRevoker;
    private readonly IResponseTimeFloor _responseTimeFloor;
    private readonly TimeProvider _timeProvider;

    public async Task<TAnswer> ResetAsync<TAnswer>(
        string email,
        string token,
        string newPassword,
        Func<PasswordResetOutcome, TAnswer> answer)
    {
        // The branches differ in cost: a wrong token fails at a cheap check, and a scheduled deletion
        // returns before it (ADR-0059).
        return await _responseTimeFloor.HoldAsync(
            ResponseTimeFloors.AccountLookup,
            async () => answer(await ResetPasswordAsync(email, token, newPassword)));
    }

    public PasswordResetService(
        UserManager<ApplicationUser> userManager,
        IUserSessionRevoker sessionRevoker,
        IResponseTimeFloor responseTimeFloor,
        TimeProvider timeProvider)
    {
        _userManager = userManager;
        _sessionRevoker = sessionRevoker;
        _responseTimeFloor = responseTimeFloor;
        _timeProvider = timeProvider;
    }

    private async Task<PasswordResetOutcome> ResetPasswordAsync(string email, string token, string newPassword)
    {
        ApplicationUser? user = await _userManager.FindByEmailAsync(email);

        // The dummy hash runs on every path: the second layer under the floor (ADR-0059 §5).
        _ = _userManager.PasswordHasher.VerifyHashedPassword(
            new ApplicationUser(), DummyPasswordHash, "DummyP@ssw0rd!");

        if (user is null)
        {
            return new PasswordResetOutcome(PasswordResetStatus.InvalidLink);
        }

        // During a scheduled deletion only the cancel link brings the account back.
        if (user.DeletionScheduledAt is not null)
        {
            return new PasswordResetOutcome(PasswordResetStatus.DeletionScheduled, user.Id);
        }

        // Only in memory. ResetPasswordAsync saves it in its one save (#874), and a refused reset saves nothing.
        user.EndWrongPasswordLock(
            _timeProvider.GetUtcNow(), _userManager.Options.Lockout.DefaultLockoutTimeSpan);

        IdentityResult result = await _userManager.ResetPasswordAsync(user, token, newPassword);

        if (!result.Succeeded)
        {
            if (result.Errors.Any(error => error.Code is "InvalidToken"))
            {
                return new PasswordResetOutcome(PasswordResetStatus.InvalidLink);
            }

            return result.IsBreachedPassword
                ? new PasswordResetOutcome(PasswordResetStatus.BreachedPassword, user.Id)
                : new PasswordResetOutcome(PasswordResetStatus.Refused, user.Id, result.Errors.ToList());
        }

        // ResetPasswordAsync gave the account a new security stamp in its one save (#874).
        await _sessionRevoker.RevokeAllAsync(user.Id.ToString());

        return new PasswordResetOutcome(PasswordResetStatus.Completed, user.Id);
    }
}

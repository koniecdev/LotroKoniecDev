using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.SecurityEvents;

/// <summary>
/// Counts a wrong sign-in password toward the lockout and records it in the same save (ADR-0075 §2). The
/// login page and the test-only password grant share it, so both count and record alike.
/// </summary>
internal sealed class WrongPasswordRecorder
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SecurityEventWriter _securityEvents;

    public WrongPasswordRecorder(UserManager<ApplicationUser> userManager, SecurityEventWriter securityEvents)
    {
        _userManager = userManager;
        _securityEvents = securityEvents;
    }

    public async Task RecordAsync(ApplicationUser user)
    {
        SecurityEvent refusal = _securityEvents.Describe(
            user.Id,
            SecurityEventKind.SignInRefused,
            SecurityEventActor.Visitor,
            user.Email,
            reason: SecurityEventReason.WrongPassword);

        // AccessFailedAsync locks the account in its own save once the count reaches the limit, so the
        // lockout is known before the call. It sets an end even when lockout is off, but then nothing locks.
        bool locksOut = user.LockoutEnabled
                        && user.AccessFailedCount + 1 >= _userManager.Options.Lockout.MaxFailedAccessAttempts;
        SecurityEvent[] securityEvents = locksOut
            ? [refusal, _securityEvents.Describe(user.Id, SecurityEventKind.LockoutStarted, SecurityEventActor.Visitor, user.Email)]
            : [refusal];

        IdentityResult result = await _securityEvents.RecordWithAsync(
            () => _userManager.AccessFailedAsync(user),
            securityEvents);

        // Another wrong password saved first, so this one did not count. It still happened, and parallel
        // guessing is what the trail is for.
        if (!result.Succeeded)
        {
            await _securityEvents.RecordNowAsync(refusal);
        }
    }
}

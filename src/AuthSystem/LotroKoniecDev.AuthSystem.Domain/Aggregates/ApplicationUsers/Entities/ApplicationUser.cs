using Microsoft.AspNetCore.Identity;

namespace LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    /// <summary>
    /// Registration no longer sets this: the account runs on the contract, not on consent (ADR-0068).
    /// It keeps what older accounts gave until the column is dropped (#1130).
    /// </summary>
    public bool DataProcessingConsentGiven { get; set; }
    public DateTimeOffset? DataProcessingConsentDate { get; set; }
    public bool PrivacyPolicyAccepted { get; set; }
    public DateTimeOffset? PrivacyPolicyAcceptedDate { get; set; }
    public bool TermsOfServiceAccepted { get; set; }
    public DateTimeOffset? TermsOfServiceAcceptedDate { get; set; }
    public DateTimeOffset? DeletionScheduledAt { get; set; }

    /// <summary>
    /// Ties every revert link to one armed undo (ADR-0048): it changes when an undo is armed, when it is
    /// used and when the account moves back while it works, and every older link dies. It cannot be the
    /// security stamp: a password change rotates that, and surviving a password change is the one thing a
    /// revert token has to do.
    /// </summary>
    public Guid? EmailChangeRevertStamp { get; set; }

    /// <summary>
    /// The address a revert restores, whatever address its link names (ADR-0048): the one the account had
    /// before the first change of the chain. Nothing overwrites it while that undo works, so a second
    /// change cannot make itself the undo target. It stays set after the undo ends, until the next change
    /// (#1789).
    /// </summary>
    public string? EmailChangeRevertTo { get; set; }

    /// <summary>
    /// The indexed lookup form of <see cref="EmailChangeRevertTo"/> for the reservation (#684), the same
    /// pair as Identity's Email and NormalizedEmail. The display form stays as the user typed it, so a
    /// restored account does not come back as FOO@EXAMPLE.COM.
    /// </summary>
    public string? NormalizedEmailChangeRevertTo { get; set; }

    /// <summary>
    /// While the revert token lives, no other account may take the address the owner still has a link
    /// back to (#684). An Identity user validator in the API enforces it on every create and update
    /// through <c>UserManager</c> (#905). Null means the address is not reserved.
    /// </summary>
    public DateTimeOffset? EmailChangeRevertArmedAt { get; set; }

    /// <summary>
    /// Arms the undo at the address the account is leaving. The fields only mean something together, so
    /// they are written in one place. The new stamp keeps a late link of an earlier undo from moving the
    /// account to the address armed here (#1789).
    /// </summary>
    /// <param name="previousEmail">The address to go back to, as the user typed it.</param>
    /// <param name="normalizedPreviousEmail">The same address through Identity's key normalizer.</param>
    /// <param name="armedAt">When the undo was armed, which starts the reservation window.</param>
    public void ArmEmailChangeRevert(
        string previousEmail, string normalizedPreviousEmail, DateTimeOffset armedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(previousEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedPreviousEmail);

        EmailChangeRevertTo = previousEmail;
        NormalizedEmailChangeRevertTo = normalizedPreviousEmail;
        EmailChangeRevertArmedAt = armedAt;
        EmailChangeRevertStamp = Guid.NewGuid();
    }

    /// <summary>
    /// Ends the chain: nothing left to undo or reserve. A disarmed row refuses every revert link, and the
    /// next arming rotates <see cref="EmailChangeRevertStamp"/>, so an older link never works again.
    /// </summary>
    public void DisarmEmailChangeRevert()
    {
        EmailChangeRevertTo = null;
        NormalizedEmailChangeRevertTo = null;
        EmailChangeRevertArmedAt = null;
    }

    /// <summary>
    /// For every password reset: the wrong guesses were against the old password (#1661). Wrong passwords
    /// lock an account for <paramref name="lockTime"/> at most, so a lock that ends later is an operator's
    /// freeze or a scheduled deletion, and it stays (ADR-0053).
    /// </summary>
    public void EndWrongPasswordLock(DateTimeOffset now, TimeSpan lockTime)
    {
        AccessFailedCount = 0;

        if (LockoutEnd <= now + lockTime)
        {
            LockoutEnd = null;
        }
    }
}

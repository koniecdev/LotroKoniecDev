using Microsoft.AspNetCore.Identity;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

internal enum EmailConfirmationStatus
{
    /// <summary>
    /// The address has no account or the token does not verify, also on a confirmed account. The caller
    /// cannot tell them apart.
    /// </summary>
    InvalidLink,

    /// <summary>
    /// The token is good, so this is the owner's second click (ADR-0059 §7).
    /// </summary>
    AlreadyConfirmed,

    /// <summary>
    /// The link verified and Identity refused the save for another reason (#869).
    /// </summary>
    Refused,

    Confirmed
}

/// <param name="UserId">Not set for <see cref="EmailConfirmationStatus.InvalidLink"/>.</param>
/// <param name="Errors">Identity's errors, set for <see cref="EmailConfirmationStatus.Refused"/>.</param>
internal sealed record EmailConfirmationOutcome(
    EmailConfirmationStatus Status,
    Guid? UserId = null,
    IReadOnlyList<IdentityError>? Errors = null);

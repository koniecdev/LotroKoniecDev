using Microsoft.AspNetCore.Identity;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

internal enum PasswordResetStatus
{
    /// <summary>
    /// The address has no account or the token does not verify. The caller cannot tell the two apart.
    /// </summary>
    InvalidLink,

    /// <summary>
    /// The caller answers as for <see cref="InvalidLink"/>: the account's state must not show.
    /// </summary>
    DeletionScheduled,

    /// <summary>
    /// The link is still good and takes another password (ADR-0066).
    /// </summary>
    BreachedPassword,

    Refused,
    Completed
}

/// <param name="UserId">Not set for <see cref="PasswordResetStatus.InvalidLink"/>.</param>
/// <param name="Errors">Identity's errors, set for <see cref="PasswordResetStatus.Refused"/>.</param>
internal sealed record PasswordResetOutcome(
    PasswordResetStatus Status,
    Guid? UserId = null,
    IReadOnlyList<IdentityError>? Errors = null);

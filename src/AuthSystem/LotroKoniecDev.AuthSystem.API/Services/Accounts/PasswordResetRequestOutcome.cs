namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

internal enum PasswordResetRequestStatus
{
    UnknownAddress,
    Throttled,
    Queued
}

/// <param name="UserId">Set when the request was queued.</param>
internal sealed record PasswordResetRequestOutcome(PasswordResetRequestStatus Status, Guid? UserId = null);

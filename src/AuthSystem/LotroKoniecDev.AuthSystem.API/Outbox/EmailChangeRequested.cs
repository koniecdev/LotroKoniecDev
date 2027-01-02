namespace LotroKoniecDev.AuthSystem.API.Outbox;

/// <summary>
/// "Someone asked to move this account to another address."
/// </summary>
/// <remarks>
/// Both addresses, unlike the id-only payloads: after a late redelivery the row may already hold the new
/// address, and the warning would go to the address the attacker chose. <c>CurrentEmail</c> also tells
/// the processor whether the request is still open. The token is still created at send time, so "the
/// link expires in 24 hours" stays true.
/// <c>SecurityStampDigest</c> is a hash of the account's security stamp at the request, never the stamp
/// itself. The processor makes no link when the stamp has changed since, for example with the password
/// (#1799). A message without it counts as changed.
/// </remarks>
public sealed record EmailChangeRequested(
    Guid IdentityUserId,
    string CurrentEmail,
    string NewEmail,
    string? SecurityStampDigest);

namespace LotroKoniecDev.AuthSystem.API.Outbox;

/// <summary>
/// "Someone asked to move this account to another address."
/// </summary>
/// <remarks>
/// Both addresses, unlike the id-only payloads: after a late redelivery the row may already hold the new
/// address, and the warning would go to the address the attacker chose. <c>CurrentEmail</c> also tells
/// the processor whether the request is still open. <c>SecurityStampDigest</c> is a hash of the security
/// stamp at the request, never the stamp: no link goes out when the stamp has changed since, or when the
/// message has no digest (#1799). The token is still created at send time, so "the link expires in 24
/// hours" stays true.
/// </remarks>
public sealed record EmailChangeRequested(
    Guid IdentityUserId,
    string CurrentEmail,
    string NewEmail,
    string? SecurityStampDigest);

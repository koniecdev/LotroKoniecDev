namespace LotroKoniecDev.AuthSystem.API.Outbox;

/// <summary>
/// "Someone tried to register with this account's address" (#860).
/// </summary>
/// <remarks>
/// Only releases before #1151 write it. It stays for the rows and parked messages they left behind.
/// <para>
/// It carries the typed address, so the consumer can drop the notice when the account moved to another
/// address while the message waited. An erasure cuts the payload back to the id (ADR-0065).
/// </para>
/// </remarks>
public sealed record RegistrationAttemptedOnExistingAccount(Guid IdentityUserId, string AttemptedEmail);

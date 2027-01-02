namespace LotroKoniecDev.AuthSystem.API.Outbox;

/// <summary>
/// "Someone typed this address into the sign-up form." Queued for every address, and only the processor
/// finds out whether it is free (ADR-0093).
/// </summary>
/// <remarks>
/// It carries an address and no account id, so an erasure could never find it. Its route therefore cuts
/// the payload once the message is sent (<see cref="OutboxRoute.ErasePayloadOnceSent"/>).
/// </remarks>
public sealed record RegistrationRequested(string Email, DateTimeOffset DocumentsAcceptedAt);

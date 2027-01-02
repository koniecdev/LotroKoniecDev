namespace LotroKoniecDev.AuthSystem.API.Outbox;

/// <param name="ErasePayloadOnceSent">
/// For a payload with personal data and no account id: the erasure finds rows by that id, so this one would
/// stay for ever (ADR-0093).
/// </param>
internal sealed record OutboxRoute(string Exchange, string RoutingKey, bool ErasePayloadOnceSent = false);

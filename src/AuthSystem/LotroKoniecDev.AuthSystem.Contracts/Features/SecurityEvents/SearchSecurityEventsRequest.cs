namespace LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;

/// <summary>
/// The admin's search for one account's security trail (spec 0015). A POST body, so a typed address stays
/// out of URLs and access logs.
/// </summary>
/// <param name="Account">The account's exact current e-mail or exact username.</param>
/// <param name="OlderThanOccurredAt">With <paramref name="OlderThanId"/>, the last event of the page before.</param>
/// <param name="HideSignIns">Leaves out sign-ins, refused sign-ins and lockouts, which a guessing attack can
/// write by the hundred.</param>
public sealed record SearchSecurityEventsRequest(
    string Account,
    DateTimeOffset? OlderThanOccurredAt = null,
    Guid? OlderThanId = null,
    bool HideSignIns = false);

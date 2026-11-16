namespace LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;

/// <summary>
/// One page of an account's security trail, newest first. A document to read, so it carries no links.
/// </summary>
/// <param name="HasOlder">More events exist; ask again with the last event's time and id.</param>
public sealed record SecurityEventsResponse(
    Guid AccountId,
    string UserName,
    string Email,
    IReadOnlyList<SecurityEventResponse> Events,
    bool HasOlder);

/// <param name="Kind">A name from <see cref="SecurityEventNames.Kinds"/>.</param>
/// <param name="Actor">A name from <see cref="SecurityEventNames.Actors"/>.</param>
/// <param name="Reason">A name from <see cref="SecurityEventNames.Reasons"/>, or null.</param>
public sealed record SecurityEventResponse(
    Guid Id,
    DateTimeOffset OccurredAt,
    string Kind,
    string Actor,
    string? IpAddress,
    string? UserAgent,
    string? MaskedEmail,
    string? MaskedNewEmail,
    string? Reason);

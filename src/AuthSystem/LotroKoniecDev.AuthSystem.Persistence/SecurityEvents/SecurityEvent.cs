using System.Net;
using LotroKoniecDev.SharedKernel.Guards;

namespace LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

/// <summary>
/// One entry in an account's security trail (spec 0015, ADR-0075). It is saved with the change it
/// describes, never changed afterwards, and only the retention job deletes it.
/// </summary>
/// <remarks>
/// There is no foreign key to the account: an erased account's rows stay until their own limit ends, and
/// the trail must never block a change to the account it describes.
/// </remarks>
public sealed class SecurityEvent
{
    public const int UserAgentMaxLength = 512;

    /// <summary>
    /// Identity's address column holds 256 characters, and the mask keeps the first one and the whole
    /// domain and adds three stars.
    /// </summary>
    public const int MaskedEmailMaxLength = 256 + 3;

    public Guid Id { get; }
    public DateTimeOffset OccurredAt { get; }
    public Guid SubjectUserId { get; }
    public SecurityEventKind Kind { get; }
    public SecurityEventActor Actor { get; }
    public IPAddress? IpAddress { get; }
    public string? UserAgent { get; }

    /// <summary>
    /// The account's address when the event happened, masked as in the logs (AUDIT-SEC-11).
    /// </summary>
    public string? MaskedEmail { get; }

    /// <summary>
    /// The address an e-mail change moves the account to, masked the same way.
    /// </summary>
    public string? MaskedNewEmail { get; }

    public SecurityEventReason? Reason { get; }

    public static SecurityEvent Create(
        Guid subjectUserId,
        SecurityEventKind kind,
        SecurityEventActor actor,
        DateTimeOffset occurredAt,
        IPAddress? ipAddress,
        string? userAgent,
        string? maskedEmail,
        string? maskedNewEmail,
        SecurityEventReason? reason)
    {
        Ensure.NotEmpty(subjectUserId);
        Ensure.IsValidNonDefaultEnum(kind);
        Ensure.IsValidNonDefaultEnum(actor);
        Ensure.NotEmpty(occurredAt);
        if (reason is { } givenReason)
        {
            Ensure.IsValidNonDefaultEnum(givenReason);
        }

        if (maskedEmail is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maskedEmail.Length, MaskedEmailMaxLength);
        }

        if (maskedNewEmail is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maskedNewEmail.Length, MaskedEmailMaxLength);
        }

        string? storedUserAgent = string.IsNullOrWhiteSpace(userAgent) ? null : CutUserAgent(userAgent);

        SecurityEvent instance = new(
            id: Guid.CreateVersion7(),
            occurredAt: occurredAt,
            subjectUserId: subjectUserId,
            kind: kind,
            actor: actor,
            ipAddress: ipAddress,
            userAgent: storedUserAgent,
            maskedEmail: maskedEmail,
            maskedNewEmail: maskedNewEmail,
            reason: reason);
        return instance;
    }

    private SecurityEvent(
        Guid id,
        DateTimeOffset occurredAt,
        Guid subjectUserId,
        SecurityEventKind kind,
        SecurityEventActor actor,
        IPAddress? ipAddress,
        string? userAgent,
        string? maskedEmail,
        string? maskedNewEmail,
        SecurityEventReason? reason)
    {
        Id = id;
        OccurredAt = occurredAt;
        SubjectUserId = subjectUserId;
        Kind = kind;
        Actor = actor;
        IpAddress = ipAddress;
        UserAgent = userAgent;
        MaskedEmail = maskedEmail;
        MaskedNewEmail = maskedNewEmail;
        Reason = reason;
    }

    private SecurityEvent()
    {
    }

    /// <summary>
    /// Cut, never refused: the browser chooses this text, and the event must be saved anyway. Never between
    /// the two halves of a surrogate pair: PostgreSQL refuses a lone half, and the change saved with the
    /// event would fail too.
    /// </summary>
    private static string CutUserAgent(string userAgent)
    {
        if (userAgent.Length <= UserAgentMaxLength)
        {
            return userAgent;
        }

        int cut = char.IsHighSurrogate(userAgent[UserAgentMaxLength - 1]) ? UserAgentMaxLength - 1 : UserAgentMaxLength;
        return userAgent[..cut];
    }
}

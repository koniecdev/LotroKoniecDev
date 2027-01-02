using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <summary>
/// The token in the "finish registration" mail. It is the whole state of a started registration, so no row
/// and no account exists until the inbox owner finishes (ADR-0093).
/// </summary>
/// <remarks>
/// Not <c>ITimeLimitedDataProtector</c>: it checks the time against the system clock, so no test could reach
/// the end of the lifetime. <c>UsedLinkNextStepCookie</c> keeps its own expiry for the same reason.
/// </remarks>
internal sealed class RegistrationLinkTokens
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private const string ProtectorPurpose = "LotroKoniecDev.AuthSystem.RegistrationLink.v1";

    private readonly IDataProtector _protector;
    private readonly TimeProvider _timeProvider;

    public string Create(string email, DateTimeOffset documentsAcceptedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        Payload payload = new(email, documentsAcceptedAt, _timeProvider.GetUtcNow() + Lifetime);
        return _protector.Protect(JsonSerializer.Serialize(payload));
    }

    /// <summary>
    /// Null for a changed, foreign or expired token.
    /// </summary>
    public RegistrationLink? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        Payload? payload = Unprotect(token);
        return payload is null || payload.ExpiresAt <= _timeProvider.GetUtcNow()
            ? null
            : new RegistrationLink(payload.Email, payload.DocumentsAcceptedAt);
    }

    public RegistrationLinkTokens(IDataProtectionProvider dataProtectionProvider, TimeProvider timeProvider)
    {
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        _timeProvider = timeProvider;
    }

    private Payload? Unprotect(string token)
    {
        try
        {
            return JsonSerializer.Deserialize<Payload>(_protector.Unprotect(token));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    private sealed record Payload(string Email, DateTimeOffset DocumentsAcceptedAt, DateTimeOffset ExpiresAt);
}

internal sealed record RegistrationLink(string Email, DateTimeOffset DocumentsAcceptedAt);

using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

/// <summary>
/// A test that changes an account by hand adds the event production would save with that change, because
/// the save-time guard refuses the save otherwise (ADR-0075). Tests never switch the guard off.
/// </summary>
internal static class SecurityEventStamp
{
    public static void Add(AuthDbContext dbContext, Guid userId, SecurityEventKind kind)
    {
        dbContext.SecurityEvents.Add(SecurityEvent.Create(
            subjectUserId: userId,
            kind: kind,
            actor: SecurityEventActor.System,
            occurredAt: DateTimeOffset.UtcNow,
            ipAddress: null,
            userAgent: null,
            maskedEmail: null,
            maskedNewEmail: null,
            reason: null));
    }
}

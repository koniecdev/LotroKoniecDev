using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

internal static class SecurityEventRows
{
    public static async Task<List<SecurityEvent>> ReadAsync(IServiceProvider services, Guid userId, SecurityEventKind kind)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.SecurityEvents
            .AsNoTracking()
            .Where(securityEvent => securityEvent.SubjectUserId == userId && securityEvent.Kind == kind)
            .ToListAsync();
    }
}

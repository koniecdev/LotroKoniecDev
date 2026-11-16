using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using LotroKoniecDev.AuthSystem.API.Services.Maintenance;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Maintenance;

/// <summary>
/// The daily retention pass of the security trail (spec 0015: 90 days) against the real table. The clock
/// is fixed, so the boundary sits exactly where a test puts it.
/// </summary>
public sealed class SecurityEventPruneServiceTests : EndpointsTestBase
{
    private static readonly DateTimeOffset FixedUtcNow = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    public SecurityEventPruneServiceTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public void TestHost_DoesNotHostTheSecurityEventPruneJob()
    {
        Factory.Services.GetServices<IHostedService>()
            .OfType<SecurityEventPruneService>()
            .ShouldBeEmpty();
    }

    /// <summary>
    /// The offsets are whole microseconds, the precision PostgreSQL keeps.
    /// </summary>
    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public async Task PruneOnceAsync_ShouldDeleteOnlyEventsOlderThanNinetyDays(int microsecondsFromTheLimit, bool pruned)
    {
        // Arrange
        Guid eventId = await AddEventAsync(FixedUtcNow - TimeSpan.FromDays(90) + TimeSpan.FromMicroseconds(microsecondsFromTheLimit));
        using SecurityEventPruneService pruneService = CreatePruneService();

        // Act
        await pruneService.PruneOnceAsync(CancellationToken.None);

        // Assert
        (await EventExistsAsync(eventId)).ShouldBe(!pruned);
    }

    private SecurityEventPruneService CreatePruneService()
    {
        TimeProvider timeProvider = Substitute.For<TimeProvider>();
        timeProvider.GetUtcNow().Returns(FixedUtcNow);

        return new SecurityEventPruneService(
            Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            timeProvider,
            NullLogger<SecurityEventPruneService>.Instance);
    }

    private async Task<Guid> AddEventAsync(DateTimeOffset occurredAt)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        SecurityEvent securityEvent = SecurityEvent.Create(
            Guid.CreateVersion7(), SecurityEventKind.SignInSucceeded, SecurityEventActor.PasswordHolder,
            occurredAt, null, null, null, null, null);
        db.SecurityEvents.Add(securityEvent);
        await db.SaveChangesAsync();
        return securityEvent.Id;
    }

    private async Task<bool> EventExistsAsync(Guid eventId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.SecurityEvents.AnyAsync(securityEvent => securityEvent.Id == eventId);
    }
}

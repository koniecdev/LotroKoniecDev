using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.SecurityEvents;

/// <summary>
/// The save-time guard (ADR-0075 §3), driven through real <see cref="UserManager{TUser}"/> saves: a guard
/// that only a direct <c>SaveChanges</c> exercises would pass whether it saw the change or not.
/// </summary>
public sealed class SecurityEventGuardTests : EndpointsTestBase
{
    private const string Password = "TestPass1!";

    public SecurityEventGuardTests(AuthSystemApiFactory appFactory) : base(appFactory)
    {
    }

    [Fact]
    public async Task UpdateAsync_ThatSchedulesADeletionWithNoEvent_ShouldBeRefusedAndChangeNothing()
    {
        // Arrange
        Guid userId = await RegisterAsync();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        user.DeletionScheduledAt = DateTimeOffset.UtcNow;

        // Act
        InvalidOperationException refusal =
            await Should.ThrowAsync<InvalidOperationException>(() => userManager.UpdateAsync(user));

        // Assert
        refusal.Message.ShouldContain(nameof(ApplicationUser.DeletionScheduledAt));
        refusal.Message.ShouldContain(userId.ToString());
        (await LoadUserAsync(userId)).DeletionScheduledAt.ShouldBeNull();
    }

    [Fact]
    public async Task UpdateAsync_ThatSchedulesADeletionWithItsEvent_ShouldSave()
    {
        // Arrange
        Guid userId = await RegisterAsync();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        user.DeletionScheduledAt = DateTimeOffset.UtcNow;
        SecurityEventStamp.Add(scope.ServiceProvider.GetRequiredService<AuthDbContext>(), userId, SecurityEventKind.DeletionScheduled);

        // Act
        IdentityResult result = await userManager.UpdateAsync(user);

        // Assert
        result.Succeeded.ShouldBeTrue();
        (await LoadUserAsync(userId)).DeletionScheduledAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task AccessFailedAsync_WithNoEvent_ShouldBeRefused()
    {
        // Arrange
        Guid userId = await RegisterAsync();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();

        // Act + Assert
        await Should.ThrowAsync<InvalidOperationException>(() => userManager.AccessFailedAsync(user));
        (await LoadUserAsync(userId)).AccessFailedCount.ShouldBe(0);
    }

    [Fact]
    public async Task CreateAsync_WithNoEvent_ShouldBeRefused()
    {
        // Arrange
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = new()
        {
            UserName = "guard" + Faker.Random.AlphaNumeric(10),
            Email = UserFactory.GenerateUniqueEmail(Faker)
        };

        // Act + Assert
        await Should.ThrowAsync<InvalidOperationException>(() => userManager.CreateAsync(user, Password));
    }

    [Fact]
    public async Task SavesOfColumnsTheTrailDoesNotWatch_ShouldPassWithNoEvent()
    {
        // Arrange: a lowered failure count (a successful sign-in) and a new security stamp record nothing.
        Guid userId = await RegisterAsync();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();

        // Act
        IdentityResult stampResult = await userManager.UpdateSecurityStampAsync(user);
        IdentityResult resetResult = await userManager.ResetAccessFailedCountAsync(user);

        // Assert
        stampResult.Succeeded.ShouldBeTrue();
        resetResult.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task ChangingOrDeletingAnEvent_ShouldBeRefused()
    {
        // Arrange
        Guid userId = await RegisterAsync();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        SecurityEvent stored = await db.SecurityEvents.FirstAsync(e => e.SubjectUserId == userId);

        // Act
        db.SecurityEvents.Remove(stored);

        // Assert
        await Should.ThrowAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        (await db.SecurityEvents.CountAsync(e => e.SubjectUserId == userId)).ShouldBeGreaterThan(0);
    }

    private async Task<Guid> RegisterAsync()
    {
        (RegisterRequest _, IdentityId id) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        return id.Value;
    }

    private async Task<ApplicationUser> LoadUserAsync(Guid userId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.Users.AsNoTracking().SingleAsync(row => row.Id == userId);
    }
}

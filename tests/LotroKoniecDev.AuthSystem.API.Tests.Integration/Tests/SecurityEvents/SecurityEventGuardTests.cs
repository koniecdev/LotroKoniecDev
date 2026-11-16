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

    /// <summary>
    /// Every watched column, in each direction the guard watches, through Identity's own save.
    /// </summary>
    [Theory]
    [InlineData(WatchedChange.AddressChanged, nameof(ApplicationUser.NormalizedEmail))]
    [InlineData(WatchedChange.AddressConfirmed, nameof(ApplicationUser.EmailConfirmed))]
    [InlineData(WatchedChange.DeletionScheduled, nameof(ApplicationUser.DeletionScheduledAt))]
    [InlineData(WatchedChange.DeletionCleared, nameof(ApplicationUser.DeletionScheduledAt))]
    [InlineData(WatchedChange.LockedOut, nameof(ApplicationUser.LockoutEnd))]
    [InlineData(WatchedChange.FailedCountUp, nameof(ApplicationUser.AccessFailedCount))]
    [InlineData(WatchedChange.PasswordRemoved, nameof(ApplicationUser.PasswordHash))]
    [InlineData(WatchedChange.PasswordSet, nameof(ApplicationUser.PasswordHash))]
    public async Task UpdateAsync_ThatChangesAWatchedColumnWithNoEvent_ShouldBeRefused(WatchedChange change, string column)
    {
        // Arrange
        Guid userId = await RegisterAsync(confirmed: change is not WatchedChange.AddressConfirmed);
        await ArrangeStartingStateAsync(userId, change);
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        string stampBefore = user.ConcurrencyStamp!;
        Apply(user, change, userManager);

        // Act
        InvalidOperationException refusal =
            await Should.ThrowAsync<InvalidOperationException>(() => userManager.UpdateAsync(user));

        // Assert
        refusal.Message.ShouldContain(column);
        (await LoadUserAsync(userId)).ConcurrencyStamp.ShouldBe(stampBefore);
    }

    [Fact]
    public async Task ModifyingAnEvent_ShouldBeRefused()
    {
        // Arrange
        Guid userId = await RegisterAsync();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        SecurityEvent stored = await db.SecurityEvents.FirstAsync(e => e.SubjectUserId == userId);
        db.Entry(stored).Property(e => e.Kind).CurrentValue = SecurityEventKind.SignInSucceeded;

        // Act + Assert
        await Should.ThrowAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task LoweringTheFailedCount_ShouldPassWithNoEvent()
    {
        // Arrange: a successful sign-in lowers the count and records nothing in that save.
        Guid userId = await RegisterAsync();
        await ArrangeStartingStateAsync(userId, WatchedChange.FailedCountUp);
        await using (AsyncServiceScope raiseScope = Factory.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> raiser = raiseScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser raised = (await raiser.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
            SecurityEventStamp.Add(raiseScope.ServiceProvider.GetRequiredService<AuthDbContext>(), userId, SecurityEventKind.SignInRefused);
            (await raiser.AccessFailedAsync(raised)).Succeeded.ShouldBeTrue();
        }

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();

        // Act
        IdentityResult result = await userManager.ResetAccessFailedCountAsync(user);

        // Assert
        result.Succeeded.ShouldBeTrue();
        (await LoadUserAsync(userId)).AccessFailedCount.ShouldBe(0);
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
    public async Task DeletingAnEvent_ShouldBeRefused()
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

    public enum WatchedChange
    {
        AddressChanged,
        AddressConfirmed,
        DeletionScheduled,
        DeletionCleared,
        LockedOut,
        FailedCountUp,
        PasswordRemoved,
        PasswordSet
    }

    private async Task<Guid> RegisterAsync(bool confirmed = true)
    {
        (RegisterRequest _, IdentityId id) = confirmed
            ? await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password)
            : await UserFactory.RegisterRandomUserUnconfirmedAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        return id.Value;
    }

    /// <summary>
    /// A clear needs a value to clear, so that value is saved first, with its event.
    /// </summary>
    private async Task ArrangeStartingStateAsync(Guid userId, WatchedChange change)
    {
        if (change is not (WatchedChange.DeletionCleared or WatchedChange.PasswordSet))
        {
            return;
        }

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        if (change is WatchedChange.DeletionCleared)
        {
            user.DeletionScheduledAt = DateTimeOffset.UtcNow;
        }
        else
        {
            user.PasswordHash = null;
        }

        SecurityEventStamp.Add(scope.ServiceProvider.GetRequiredService<AuthDbContext>(), userId, SecurityEventKind.DeletionScheduled);
        (await userManager.UpdateAsync(user)).Succeeded.ShouldBeTrue();
    }

    private static void Apply(ApplicationUser user, WatchedChange change, UserManager<ApplicationUser> userManager)
    {
        switch (change)
        {
            case WatchedChange.AddressChanged:
                user.Email = "moved." + Guid.NewGuid().ToString("N") + "@shire.me";
                break;
            case WatchedChange.AddressConfirmed:
                user.EmailConfirmed = true;
                break;
            case WatchedChange.DeletionScheduled:
                user.DeletionScheduledAt = DateTimeOffset.UtcNow;
                break;
            case WatchedChange.DeletionCleared:
                user.DeletionScheduledAt = null;
                break;
            case WatchedChange.LockedOut:
                user.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(5);
                break;
            case WatchedChange.FailedCountUp:
                user.AccessFailedCount++;
                break;
            case WatchedChange.PasswordRemoved:
                user.PasswordHash = null;
                break;
            case WatchedChange.PasswordSet:
                user.PasswordHash = userManager.PasswordHasher.HashPassword(user, Password);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    private async Task<ApplicationUser> LoadUserAsync(Guid userId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.Users.AsNoTracking().SingleAsync(row => row.Id == userId);
    }
}

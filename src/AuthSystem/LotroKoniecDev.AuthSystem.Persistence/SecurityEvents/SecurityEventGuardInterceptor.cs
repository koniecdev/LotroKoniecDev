using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

/// <summary>
/// Refuses a save that changes what the security trail watches on an account and records no event for
/// that account, and any save that changes or deletes an event (ADR-0075 §3). So a writer that forgets
/// its event fails a test instead of passing silently.
/// </summary>
/// <remarks>
/// It compares each column's loaded value with its current one, because <c>UserStore.UpdateAsync</c> marks
/// every column modified. It cannot see a password changed from one value to another (a rehash looks the
/// same), an event that writes nothing, or <c>ExecuteUpdate</c> and <c>ExecuteDelete</c>. A change detection
/// between a writer's edit and Identity's save hides the edit from it: it then lets the save through and
/// never refuses one by mistake.
/// </remarks>
internal sealed class SecurityEventGuardInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        Check(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Check(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Check(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        // EF Core detects changes only after the interceptors ran.
        context.ChangeTracker.DetectChanges();

        HashSet<Guid> recordedAccounts = [];
        foreach (EntityEntry<SecurityEvent> entry in context.ChangeTracker.Entries<SecurityEvent>())
        {
            if (entry.State is EntityState.Modified or EntityState.Deleted)
            {
                throw new InvalidOperationException(
                    $"Security event {entry.Entity.Id} was {entry.State}. Security events are append-only; " +
                    "only the retention job deletes them (ADR-0075).");
            }

            if (entry.State is EntityState.Added)
            {
                recordedAccounts.Add(entry.Entity.SubjectUserId);
            }
        }

        foreach (EntityEntry<ApplicationUser> entry in context.ChangeTracker.Entries<ApplicationUser>())
        {
            if (AuditedChangeOf(entry) is { } change && !recordedAccounts.Contains(entry.Entity.Id))
            {
                throw new InvalidOperationException(
                    $"Account {entry.Entity.Id}: {change} in a save that records no security event for this " +
                    "account. Record the event in the same save (ADR-0075).");
            }
        }
    }

    private static string? AuditedChangeOf(EntityEntry<ApplicationUser> entry)
    {
        if (entry.State is EntityState.Added)
        {
            return "the account was created";
        }

        if (entry.State is not EntityState.Modified)
        {
            return null;
        }

        PropertyEntry<ApplicationUser, string?> normalizedEmail = entry.Property(user => user.NormalizedEmail);
        if (!string.Equals(normalizedEmail.OriginalValue, normalizedEmail.CurrentValue, StringComparison.Ordinal))
        {
            return nameof(ApplicationUser.NormalizedEmail) + " changed";
        }

        PropertyEntry<ApplicationUser, bool> emailConfirmed = entry.Property(user => user.EmailConfirmed);
        if (!emailConfirmed.OriginalValue && emailConfirmed.CurrentValue)
        {
            return nameof(ApplicationUser.EmailConfirmed) + " became true";
        }

        PropertyEntry<ApplicationUser, DateTimeOffset?> deletionScheduledAt =
            entry.Property(user => user.DeletionScheduledAt);
        if (deletionScheduledAt.OriginalValue is null != deletionScheduledAt.CurrentValue is null)
        {
            return nameof(ApplicationUser.DeletionScheduledAt) + " was set or cleared";
        }

        PropertyEntry<ApplicationUser, DateTimeOffset?> lockoutEnd = entry.Property(user => user.LockoutEnd);
        if (lockoutEnd.CurrentValue is not null && lockoutEnd.OriginalValue != lockoutEnd.CurrentValue)
        {
            return nameof(ApplicationUser.LockoutEnd) + " was set";
        }

        PropertyEntry<ApplicationUser, int> accessFailedCount = entry.Property(user => user.AccessFailedCount);
        if (accessFailedCount.CurrentValue > accessFailedCount.OriginalValue)
        {
            return nameof(ApplicationUser.AccessFailedCount) + " went up";
        }

        PropertyEntry<ApplicationUser, string?> passwordHash = entry.Property(user => user.PasswordHash);
        if (passwordHash.OriginalValue is null != passwordHash.CurrentValue is null)
        {
            return nameof(ApplicationUser.PasswordHash) + " was set or removed";
        }

        return null;
    }
}

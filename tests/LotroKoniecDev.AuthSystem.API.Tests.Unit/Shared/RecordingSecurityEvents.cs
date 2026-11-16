using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.SecurityEvents;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Settings;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;

/// <summary>
/// A real <see cref="SecurityEventWriter"/> with no database behind it. An event that joins the request's
/// save stays in the detached request context; one saved on its own is captured here and never sent.
/// </summary>
internal sealed class RecordingSecurityEvents : IDisposable
{
    private readonly ServiceProvider _ownSaveServices;
    private readonly AuthDbContext? _ownedRequestDbContext;

    public List<SecurityEvent> SavedOnTheirOwn { get; } = [];

    public SecurityEventWriter Writer { get; }

    public void Dispose()
    {
        _ownedRequestDbContext?.Dispose();
        _ownSaveServices.Dispose();
    }

    /// <param name="requestDbContext">The test's own detached context, when it has one; otherwise one is made.</param>
    public RecordingSecurityEvents(AuthDbContext? requestDbContext = null, TimeProvider? timeProvider = null)
    {
        SavingCapture capture = new(SavedOnTheirOwn);
        _ownSaveServices = new ServiceCollection()
            .AddScoped(_ => new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
                .UseNpgsql()
                .AddInterceptors(capture)
                .Options))
            .BuildServiceProvider();

        _ownedRequestDbContext = requestDbContext is null ? CreateDetachedDbContext() : null;

        Writer = new SecurityEventWriter(
            requestDbContext ?? _ownedRequestDbContext!,
            _ownSaveServices.GetRequiredService<IServiceScopeFactory>(),
            new HttpContextAccessor(),
            new RateLimitPartitionKeyResolver(Microsoft.Extensions.Options.Options.Create(new FrontendCallerSettings())),
            timeProvider ?? TimeProvider.System);
    }

    private static AuthDbContext CreateDetachedDbContext() =>
        new(new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql()
            .Options);

    /// <summary>
    /// Skips the save, so a context with no connection string can still "save" its events.
    /// </summary>
    private sealed class SavingCapture : SaveChangesInterceptor
    {
        private readonly List<SecurityEvent> _saved;

        public SavingCapture(List<SecurityEvent> saved)
        {
            _saved = saved;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            List<SecurityEvent> added = eventData.Context!.ChangeTracker.Entries<SecurityEvent>()
                .Where(entry => entry.State == EntityState.Added)
                .Select(entry => entry.Entity)
                .ToList();
            _saved.AddRange(added);
            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(added.Count));
        }
    }
}

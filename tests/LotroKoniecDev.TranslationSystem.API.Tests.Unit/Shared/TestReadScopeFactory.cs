using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// The handlers that cache counters resolve their read context from a new scope per computation, so
/// they need a real <see cref="IServiceScopeFactory"/> around the fake.
/// </summary>
internal static class TestReadScopeFactory
{
    public static IServiceScopeFactory Create(IApplicationReadDbContext readDbContext) => Create(() => readDbContext);

    /// <summary>Runs <paramref name="openReadDbContext"/> once per scope, so a test can fail or act there.</summary>
    public static IServiceScopeFactory Create(Func<IApplicationReadDbContext> openReadDbContext)
    {
        ServiceCollection services = new();
        services.AddScoped<IApplicationReadDbContext>(_ => openReadDbContext());
        return services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
    }
}

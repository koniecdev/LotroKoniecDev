using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

internal static class WriteContextInterceptorHost
{
    /// <summary>
    /// The API host with <paramref name="interceptor"/> on its write context. AddDbContext calls add up since
    /// EF Core 9, so the factory's own SQL recorder stays.
    /// </summary>
    public static WebApplicationFactory<Program> WithWriteContextInterceptor(
        this TranslationSystemApiFactory factory,
        IInterceptor interceptor)
        => factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddDbContext<ApplicationWriteDbContext>(
                options => options.AddInterceptors(interceptor),
                contextLifetime: ServiceLifetime.Scoped,
                optionsLifetime: ServiceLifetime.Singleton)));
}

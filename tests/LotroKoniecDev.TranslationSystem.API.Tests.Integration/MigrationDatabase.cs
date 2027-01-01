using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// An empty database for a test that runs migrations itself, through the context the prod migrator builds. It
/// sits on the server of the shared database, which stays untouched.
/// </summary>
internal sealed class MigrationDatabase : IAsyncDisposable
{
    private readonly TranslationSystemApiFactory _factory;
    private readonly string _name;

    public ApplicationWriteDbContext DbContext { get; }

    public async ValueTask DisposeAsync()
    {
        string connectionString = DbContext.Database.GetConnectionString()!;
        await DbContext.DisposeAsync();

        await using (NpgsqlConnection pooled = new(connectionString))
        {
            NpgsqlConnection.ClearPool(pooled);
        }

        await ExecuteOnSharedDatabaseAsync(_factory, $"DROP DATABASE {_name} WITH (FORCE);");
    }

    /// <param name="factory">Its PostgreSQL server holds the new database.</param>
    /// <param name="name">The database's name, one for each test class.</param>
    /// <param name="migratorOptions">
    /// Settings of the migrator's own sessions, such as <c>-c deadlock_timeout=30s</c>. EF runs a migration again
    /// after a deadlock, so a test of the locks needs the other side to fail first.
    /// </param>
    public static async Task<MigrationDatabase> CreateAsync(
        TranslationSystemApiFactory factory,
        string name,
        string? migratorOptions = null)
    {
        // xUnit skips a test class's DisposeAsync when its InitializeAsync throws, so a failed run may leave
        // the database.
        await ExecuteOnSharedDatabaseAsync(factory, $"DROP DATABASE IF EXISTS {name} WITH (FORCE);");
        string sharedConnectionString = await ExecuteOnSharedDatabaseAsync(factory, $"CREATE DATABASE {name};");
        string connectionString = new NpgsqlConnectionStringBuilder(sharedConnectionString)
        {
            Database = name,
            Options = migratorOptions
        }.ConnectionString;

        return new MigrationDatabase(
            factory,
            name,
            new ApplicationWriteDbContextDesignTimeFactory().CreateDbContext(["--connection", connectionString]));
    }

    private MigrationDatabase(TranslationSystemApiFactory factory, string name, ApplicationWriteDbContext dbContext)
    {
        _factory = factory;
        _name = name;
        DbContext = dbContext;
    }

    private static async Task<string> ExecuteOnSharedDatabaseAsync(TranslationSystemApiFactory factory, string sql)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationWriteDbContext sharedDbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        await sharedDbContext.Database.ExecuteSqlRawAsync(sql);
        return sharedDbContext.Database.GetConnectionString()!;
    }
}

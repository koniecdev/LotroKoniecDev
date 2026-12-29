using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// The clean-up settings of the texts table (#1924), read from PostgreSQL after all migrations. A fresh
/// database, because the shared one can hold the next release's schema (ADR-0024).
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationsCleanUpSettingsMigrationTests : IAsyncLifetime
{
    private const string DatabaseName = "translations_clean_up_settings_migration";

    private readonly TranslationSystemApiFactory _factory;
    private ApplicationWriteDbContext _dbContext = null!;

    public async Task InitializeAsync()
    {
        // xUnit skips DisposeAsync when InitializeAsync throws, so a failed run may leave the database.
        await ExecuteOnSharedDatabaseAsync($"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE);");
        string sharedConnectionString = await ExecuteOnSharedDatabaseAsync($"CREATE DATABASE {DatabaseName};");
        string connectionString = new NpgsqlConnectionStringBuilder(sharedConnectionString) { Database = DatabaseName }
            .ConnectionString;

        _dbContext = new ApplicationWriteDbContextDesignTimeFactory().CreateDbContext(["--connection", connectionString]);
    }

    public async Task DisposeAsync()
    {
        string connectionString = _dbContext.Database.GetConnectionString()!;
        await _dbContext.DisposeAsync();

        await using (NpgsqlConnection pooled = new(connectionString))
        {
            NpgsqlConnection.ClearPool(pooled);
        }

        await ExecuteOnSharedDatabaseAsync($"DROP DATABASE {DatabaseName} WITH (FORCE);");
    }

    [Fact]
    public async Task Migrate_ShouldStartACleanUpAfterHalfAPercentOfTheTextsChangedOrWereAdded()
    {
        // Act: with no target, EF also refuses a model that the migrations do not match.
        await _dbContext.Database.MigrateAsync();

        // Assert
        List<string> settings = await _dbContext.Database.SqlQuery<string>($"""
            SELECT unnest(reloptions) AS "Value" FROM pg_class
            WHERE oid = 'translation."Translations"'::regclass
            """).ToListAsync();
        settings.ShouldBe(
        [
            "autovacuum_vacuum_scale_factor=0.005",
            "autovacuum_vacuum_insert_scale_factor=0.005"
        ], ignoreOrder: true);
    }

    public TranslationsCleanUpSettingsMigrationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<string> ExecuteOnSharedDatabaseAsync(string sql)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext sharedDbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        await sharedDbContext.Database.ExecuteSqlRawAsync(sql);
        return sharedDbContext.Database.GetConnectionString()!;
    }
}

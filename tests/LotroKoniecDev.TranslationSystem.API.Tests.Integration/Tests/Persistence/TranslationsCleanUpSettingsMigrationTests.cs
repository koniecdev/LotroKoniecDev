using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// The clean-up settings of the texts table (#1924), read from PostgreSQL after all migrations. A database of
/// its own, because the shared one can hold the next release's schema (ADR-0024).
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationsCleanUpSettingsMigrationTests
{
    private readonly TranslationSystemApiFactory _factory;

    [Fact]
    public async Task Migrate_WithAllMigrations_ShouldSetBothCleanUpSettingsToHalfAPercent()
    {
        // Arrange
        await using MigrationDatabase database =
            await MigrationDatabase.CreateAsync(_factory, "translations_clean_up_settings_migration");

        // Act: with no target, EF also refuses a model that the migrations do not match.
        await database.DbContext.Database.MigrateAsync();

        // Assert
        List<string> settings = await database.DbContext.Database.SqlQuery<string>($"""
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
}

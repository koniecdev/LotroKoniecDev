using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// Reads the migrations, not the database: this suite also runs on the next release's schema (ADR-0024),
/// which may hold more indexes. EF compares its model only with the snapshot, so it does not notice an
/// index that a migration lacks.
/// </summary>
[Collection("TranslationApi")]
public sealed class CatalogMigrationTests
{
    private static readonly string[] CatalogTables = ["CatalogEntries", "CatalogTextSlots", "CompanionDatasets"];

    private readonly TranslationSystemApiFactory _factory;

    [Fact]
    public void AddGameContentCatalog_ShouldOnlyCreateTablesAndIndexes()
    {
        // Arrange
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        AddGameContentCatalog migration = new() { ActiveProvider = dbContext.Database.ProviderName! };

        // Act
        IReadOnlyList<MigrationOperation> operations = migration.UpOperations;

        // Assert
        operations.ShouldNotBeEmpty();
        operations.ShouldAllBe(operation => operation.GetType() == typeof(CreateTableOperation)
            || operation.GetType() == typeof(CreateIndexOperation));
        operations.OfType<CreateTableOperation>()
            .Select(operation => operation.Name)
            .ShouldBe(CatalogTables, ignoreOrder: true);
    }

    [Fact]
    public void Migrations_CatalogTables_ShouldHaveExactlyThePlannedIndexes()
    {
        // Arrange
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        IMigrationsAssembly migrationsAssembly = dbContext.GetService<IMigrationsAssembly>();

        // Act
        MigrationOperation[] operations = [.. migrationsAssembly.Migrations.Values
            .SelectMany(migrationType => migrationsAssembly.CreateMigration(migrationType, dbContext.Database.ProviderName!).UpOperations)];
        string[] createdIndexes = [.. operations.OfType<CreateIndexOperation>()
            .Where(operation => CatalogTables.Contains(operation.Table))
            .Select(Describe)];
        string[] droppedIndexes = [.. operations.OfType<DropIndexOperation>()
            .Where(operation => CatalogTables.Contains(operation.Table))
            .Select(operation => operation.Name)];

        // Assert
        createdIndexes.ShouldBe(
        [
            "CatalogEntries (Did, Kind) unique",
            "CatalogEntries (Kind, Category, Level, Name)",
            "CatalogEntries (Name) gin gin_trgm_ops",
            "CatalogTextSlots (EntryId, SortOrder) unique",
            "CatalogTextSlots (FileId, GossipId)",
            "CompanionDatasets (ImportedById)",
        ], ignoreOrder: true);
        droppedIndexes.ShouldBeEmpty();
    }

    public CatalogMigrationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static string Describe(CreateIndexOperation operation)
    {
        string?[] parts =
        [
            $"{operation.Table} ({string.Join(", ", operation.Columns)})",
            operation.IsUnique ? "unique" : null,
            operation.FindAnnotation("Npgsql:IndexMethod")?.Value as string,
            operation.FindAnnotation("Npgsql:IndexOperators")?.Value is string[] operators ? string.Join(", ", operators) : null,
            operation.Filter is null ? null : $"where {operation.Filter}",
        ];

        return string.Join(' ', parts.OfType<string>());
    }
}

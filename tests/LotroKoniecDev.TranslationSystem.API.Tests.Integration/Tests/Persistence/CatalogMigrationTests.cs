using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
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
/// index or a key that a migration has wrong.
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
    public void AddGameContentCatalog_ShouldCreateExactlyThePlannedColumns()
    {
        // Arrange
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        AddGameContentCatalog migration = new() { ActiveProvider = dbContext.Database.ProviderName! };

        // Act
        string[] columns = [.. migration.UpOperations.OfType<CreateTableOperation>()
            .SelectMany(table => table.Columns.Select(column =>
                $"{table.Name}.{column.Name} {column.ColumnType}{(column.IsNullable ? " null" : string.Empty)}"))];

        // Assert: the value objects check a text before the database does, so no other test sees a lost length.
        columns.ShouldBe(
        [
            "CatalogEntries.Id uuid",
            "CatalogEntries.Did integer",
            "CatalogEntries.Kind character varying(50)",
            "CatalogEntries.Name character varying(256)",
            "CatalogEntries.Category character varying(100) null",
            "CatalogEntries.Level integer null",
            "CatalogTextSlots.Id uuid",
            "CatalogTextSlots.EntryId uuid",
            "CatalogTextSlots.Role character varying(50)",
            "CatalogTextSlots.ObjectiveIndex integer null",
            "CatalogTextSlots.SortOrder integer",
            "CatalogTextSlots.FileId integer",
            "CatalogTextSlots.GossipId bigint",
            "CompanionDatasets.Id uuid",
            "CompanionDatasets.Label character varying(100)",
            "CompanionDatasets.ImportedAt timestamp with time zone",
            "CompanionDatasets.ImportedById uuid",
            "CompanionDatasets.PerKind jsonb",
        ], ignoreOrder: true);
    }

    [Fact]
    public void Migrations_CatalogTables_ShouldHaveExactlyThePlannedIndexes()
    {
        // Act
        MigrationOperation[] operations = ReadOperationsOfAllMigrations();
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

    [Fact]
    public void Migrations_CatalogTables_ShouldHaveOnlyOurIdAsTheKey()
    {
        // Act
        MigrationOperation[] operations = ReadOperationsOfAllMigrations();
        string[] createdKeys = [.. operations.OfType<CreateTableOperation>()
            .Where(operation => CatalogTables.Contains(operation.Name))
            .Select(operation => $"{operation.Name} ({string.Join(", ", operation.PrimaryKey?.Columns ?? [])})")];
        string[] changedKeys =
        [
            .. operations.OfType<AddPrimaryKeyOperation>()
                .Where(operation => CatalogTables.Contains(operation.Table))
                .Select(operation => operation.Name),
            .. operations.OfType<DropPrimaryKeyOperation>()
                .Where(operation => CatalogTables.Contains(operation.Table))
                .Select(operation => operation.Name),
        ];

        // Assert: an id of the game is never a key or a part of one (#1425).
        createdKeys.ShouldBe(
            ["CatalogEntries (Id)", "CatalogTextSlots (Id)", "CompanionDatasets (Id)"], ignoreOrder: true);
        changedKeys.ShouldBeEmpty();
    }

    [Fact]
    public void Migrations_KindColumn_ShouldFitEveryKind()
    {
        // Act
        AddColumnOperation kindColumn = ReadOperationsOfAllMigrations().OfType<CreateTableOperation>()
            .Single(operation => operation.Name == "CatalogEntries")
            .Columns.Single(column => column.Name == "Kind");

        // Assert: no value object checks it, because the names are ours.
        Enum.GetNames<CatalogKind>().ShouldAllBe(kind => kind.Length <= kindColumn.MaxLength);
    }

    public CatalogMigrationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private MigrationOperation[] ReadOperationsOfAllMigrations()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        IMigrationsAssembly migrationsAssembly = dbContext.GetService<IMigrationsAssembly>();

        return [.. migrationsAssembly.Migrations.Values
            .SelectMany(migrationType => migrationsAssembly.CreateMigration(migrationType, dbContext.Database.ProviderName!).UpOperations)];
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

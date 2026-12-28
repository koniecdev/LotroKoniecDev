using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// Reads the migration, not the database: this suite also runs on the next release's schema (ADR-0024).
/// EF compares its model only with the snapshot, so it does not notice a column, a key or an index that the
/// migration has wrong.
/// </summary>
[Collection("TranslationApi")]
public sealed class GlossaryMigrationTests
{
    private readonly TranslationSystemApiFactory _factory;

    [Fact]
    public void AddGlossary_ShouldCreateExactlyThePlannedColumns()
    {
        // Act
        string[] columns = [.. ReadOperations().OfType<CreateTableOperation>()
            .SelectMany(table => table.Columns.Select(column =>
                $"{table.Name}.{column.Name} {column.ColumnType}{(column.IsNullable ? " null" : string.Empty)}"))];

        // Assert: the value objects check a text before the database does, so no other test sees a lost length.
        columns.ShouldBe(
        [
            "GlossaryEntries.Id uuid",
            "GlossaryEntries.EnglishTerm character varying(100)",
            "GlossaryEntries.PolishTerm character varying(100)",
            "GlossaryEntries.Note character varying(500) null",
            "GlossaryEntries.OtherPolishForms character varying(2019)",
            "GlossaryEntries.WarnsWhenMissing boolean",
            "GlossaryEntries.MatchText character varying(100)",
            "GlossaryEntries.IsRemoved boolean",
            "GlossaryEntries.Version integer",
            "GlossaryEntries.xmin xid",
            "GlossaryChanges.Id uuid",
            "GlossaryChanges.EntryId uuid",
            "GlossaryChanges.Kind character varying(100)",
            "GlossaryChanges.AuthorId uuid",
            "GlossaryChanges.ChangedAt timestamp with time zone",
            "GlossaryChanges.BeforeEnglishTerm character varying(100) null",
            "GlossaryChanges.BeforePolishTerm character varying(100) null",
            "GlossaryChanges.BeforeNote character varying(500) null",
            "GlossaryChanges.BeforeOtherPolishForms character varying(2019) null",
            "GlossaryChanges.BeforeWarnsWhenMissing boolean null",
            "GlossaryChanges.AfterEnglishTerm character varying(100) null",
            "GlossaryChanges.AfterPolishTerm character varying(100) null",
            "GlossaryChanges.AfterNote character varying(500) null",
            "GlossaryChanges.AfterOtherPolishForms character varying(2019) null",
            "GlossaryChanges.AfterWarnsWhenMissing boolean null",
        ], ignoreOrder: true);
    }

    [Fact]
    public void AddGlossary_ShouldMakeOurIdTheKeyOfBothTables()
    {
        // Act
        string[] keys = [.. ReadOperations().OfType<CreateTableOperation>()
            .Select(table => $"{table.Name} ({string.Join(", ", table.PrimaryKey?.Columns ?? [])})")];

        // Assert
        keys.ShouldBe(["GlossaryEntries (Id)", "GlossaryChanges (Id)"], ignoreOrder: true);
    }

    [Fact]
    public void AddGlossary_ShouldCreateExactlyThePlannedIndexes()
    {
        // Act
        string[] indexes = [.. ReadOperations().OfType<CreateIndexOperation>()
            .Select(index => $"{index.Table} ({string.Join(", ", index.Columns)})"
                + $"{(index.IsUnique ? " unique" : string.Empty)}{(index.Filter is null ? string.Empty : $" where {index.Filter}")}")];

        // Assert
        indexes.ShouldBe(
        [
            "GlossaryEntries (MatchText, PolishTerm) unique where NOT \"IsRemoved\"",
            "GlossaryChanges (EntryId, ChangedAt)",
            "GlossaryChanges (ChangedAt)",
            "GlossaryChanges (AuthorId)",
        ], ignoreOrder: true);
    }

    [Fact]
    public void AddGlossary_ShouldCreateExactlyThePlannedForeignKeys()
    {
        // Act
        string[] foreignKeys = [.. ReadOperations().OfType<CreateTableOperation>()
            .SelectMany(table => table.ForeignKeys)
            .Select(key => $"{key.Table} ({string.Join(", ", key.Columns)}) -> {key.PrincipalTable} on delete {key.OnDelete}")];

        // Assert: Restrict keeps the history and the name of its author.
        foreignKeys.ShouldBe(
        [
            "GlossaryChanges (EntryId) -> GlossaryEntries on delete Restrict",
            "GlossaryChanges (AuthorId) -> Translators on delete Restrict",
        ], ignoreOrder: true);
    }

    public GlossaryMigrationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private IReadOnlyList<MigrationOperation> ReadOperations()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        return new AddGlossary { ActiveProvider = dbContext.Database.ProviderName! }.UpOperations;
    }
}

using LotroKoniecDev.Architecture.Tests.Unit.Shared;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Migrations.Operations.Builders;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace LotroKoniecDev.Architecture.Tests.Unit.Tests;

/// <summary>
/// ADR-0023 §4: a migration that can fail on live rows, or break the release that still runs, carries a
/// written reason in its file.
/// </summary>
public sealed class MigrationSafetyTests
{
    private const string Provider = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private const string Schema = "translation";
    private const string ExistingTable = "Translations";
    private const string NewTable = "Glossaries";

    public static TheoryData<string, Action<MigrationBuilder>> SafeOnAnExistingTable => new()
    {
        { "nullable column", up => up.AddColumn<string>("Note", ExistingTable, "text", schema: Schema, nullable: true) },
        {
            "required column with a default value",
            up => up.AddColumn<string>("Note", ExistingTable, "text", schema: Schema, nullable: false, defaultValue: "")
        },
        {
            "required column with a default expression",
            up => up.AddColumn<DateTimeOffset>(
                "At", ExistingTable, "timestamptz", schema: Schema, nullable: false, defaultValueSql: "now()")
        },
        { "plain index", up => up.CreateIndex("IX_Note", ExistingTable, "Note", Schema) },
        { "new schema", up => up.EnsureSchema("catalog") },
    };

    public static TheoryData<string, Action<MigrationBuilder>> SafeOnlyOnANewTable => new()
    {
        { "AddColumn Note", up => up.AddColumn<string>("Note", NewTable, "text", schema: Schema, nullable: false) },
        { "CreateIndex IX_Note", up => up.CreateIndex("IX_Note", NewTable, "Note", Schema, unique: true) },
        { "AddUniqueConstraint AK_Note", up => up.AddUniqueConstraint("AK_Note", NewTable, "Note", Schema) },
        { "AddCheckConstraint CK_Note", up => up.AddCheckConstraint("CK_Note", NewTable, "\"Note\" <> ''", Schema) },
        { "AddPrimaryKey PK_Note", up => up.AddPrimaryKey("PK_Note", NewTable, "Note", Schema) },
        {
            "AddForeignKey FK_Note",
            up => up.AddForeignKey("FK_Note", NewTable, "Note", ExistingTable, Schema, Schema, "Id")
        },
    };

    public static TheoryData<string, Action<MigrationBuilder>> RiskyOnAnExistingTable => new()
    {
        {
            "AddColumn Note on translation.Translations",
            up => up.AddColumn<string>("Note", ExistingTable, "text", schema: Schema, nullable: false)
        },
        {
            "AddColumn Lower on translation.Translations",
            up => up.AddColumn<string>(
                "Lower", ExistingTable, "text", schema: Schema, nullable: true, computedColumnSql: "lower(\"Note\")", stored: true)
        },
        {
            "AddColumn Search on translation.Translations",
            up => up.AddColumn<string>("Search", ExistingTable, "tsvector", schema: Schema, nullable: true)
                .Annotation("Npgsql:TsVectorConfig", "simple")
        },
        {
            "AddColumn Number on translation.Translations",
            up => up.AddColumn<int>("Number", ExistingTable, "integer", schema: Schema, nullable: false, defaultValue: 0)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn)
        },
        { "AlterColumn Note on translation.Translations", up => up.AlterColumn<string>("Note", ExistingTable, "text", schema: Schema) },
        { "DropColumn Note on translation.Translations", up => up.DropColumn("Note", ExistingTable, Schema) },
        { "DropColumn Note on Translations", up => up.DropColumn("Note", ExistingTable) },
        { "RenameColumn Note on translation.Translations", up => up.RenameColumn("Note", ExistingTable, "Remark", Schema) },
        { "DropTable on translation.Translations", up => up.DropTable(ExistingTable, Schema) },
        { "RenameTable on translation.Translations", up => up.RenameTable(ExistingTable, Schema, "Rows", Schema) },
        { "DropPrimaryKey PK_Translations on translation.Translations", up => up.DropPrimaryKey("PK_Translations", ExistingTable, Schema) },
        { "DropIndex IX_Note on translation.Translations", up => up.DropIndex("IX_Note", ExistingTable, Schema) },
        { "RenameIndex IX_Note on translation.Translations", up => up.RenameIndex("IX_Note", "IX_Remark", ExistingTable, Schema) },
        { "DropIndex IX_Note (no table)", up => up.DropIndex("IX_Note") },
        { "RenameIndex IX_Note (no table)", up => up.RenameIndex("IX_Note", "IX_Remark") },
        { "AlterDatabase (no table)", up => up.AlterDatabase().Annotation("Npgsql:PostgresExtension:pg_trgm", ",,") },
        { "Sql (no table)", up => up.Sql("SELECT 1") },
    };

    [Fact]
    public void ProductionMigrations_RiskyOperation_CarriesAWrittenReason()
    {
        List<string> violations = ProductionMigrations.All.SelectMany(MigrationSafety.ViolationsOf).ToList();

        violations.ShouldBeEmpty(MigrationSafety.Report(violations));
    }

    [Fact]
    public void ProductionMigrations_EveryMigrationFile_IsLoaded()
    {
        HashSet<string> loadedIds = ProductionMigrations.All.Select(migration => migration.Id).ToHashSet();

        List<string> notLoaded = ProductionMigrations.FileIds.Where(id => !loadedIds.Contains(id)).ToList();

        notLoaded.ShouldBeEmpty(
            "A migration this suite does not load escapes the check. Check the [Migration] attribute in its Designer " +
            "file, and add its project to ProductionAssemblies.All. A file that is not a migration belongs outside " +
            $"the Migrations folder:{ViolationReport.Format(notLoaded)}");
    }

    [Fact]
    public void ProductionMigrations_EveryLoadedMigration_HasItsFile()
    {
        List<string> withoutAFile = ProductionMigrations.All
            .Where(migration => !ProductionMigrations.FileIds.Contains(migration.Id))
            .Select(migration => $"{migration.Project}, {migration.Id}")
            .ToList();

        withoutAFile.ShouldBeEmpty(
            "The comment of these migrations cannot be read. Put each file in the Migrations folder of its project " +
            $"and name it <id>.cs:{ViolationReport.Format(withoutAFile)}");
    }

    [Fact]
    public void ProductionMigrations_BothWriteContexts_Contribute()
    {
        string[] persistenceProjects =
        [
            ProductionAssemblies.TranslationSystemPersistence.GetName().Name!,
            ProductionAssemblies.AuthSystemPersistence.GetName().Name!,
        ];

        persistenceProjects.ShouldBeSubsetOf(
            ProductionMigrations.All.Select(migration => migration.Project),
            "a scan that finds no migrations would pass every rule here");
    }

    [Fact]
    public void ProductionMigrations_StepOnlyForPostgres_IsLoaded()
    {
        IReadOnlyList<ProductionMigration> migrations = ProductionMigrations.Of([typeof(PostgresOnlyMigration)]);

        migrations.SelectMany(migration => MigrationSafety.RiskyOperationsOf(migration.Operations))
            .ShouldBe(["DropTable on translation.Translations"]);
    }

    [Fact]
    public void ProductionMigrations_MigrationWithNoMigrationAttribute_IsNotLoaded()
    {
        IReadOnlyList<ProductionMigration> migrations = ProductionMigrations.Of([typeof(MigrationWithNoAttribute)]);

        migrations.ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(SafeOnAnExistingTable))]
    public void RiskyOperationsOf_SafeOperationOnAnExistingTable_FindsNothing(string operation, Action<MigrationBuilder> up)
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(up));

        risky.ShouldBeEmpty(operation);
    }

    [Theory]
    [MemberData(nameof(RiskyOnAnExistingTable))]
    public void RiskyOperationsOf_RiskyOperationOnAnExistingTable_NamesItAndItsTable(string expected, Action<MigrationBuilder> up)
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(up));

        risky.ShouldBe([expected]);
    }

    [Theory]
    [MemberData(nameof(SafeOnlyOnANewTable))]
    public void RiskyOperationsOf_OnATableTheMigrationCreates_FindsNothing(string operation, Action<MigrationBuilder> up)
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(CreateNewTable, up));

        risky.ShouldBeEmpty(operation);
    }

    [Theory]
    [MemberData(nameof(SafeOnlyOnANewTable))]
    public void RiskyOperationsOf_OnATableTheMigrationDoesNotCreate_FindsIt(string operation, Action<MigrationBuilder> up)
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(up));

        risky.ShouldBe([$"{operation} on translation.Glossaries"]);
    }

    [Fact]
    public void RiskyOperationsOf_NewTableWithTheSameNameInAnotherSchema_StillFindsTheOldOne()
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(
            up => up.CreateTable(ExistingTable, NewTableColumns, schema: "catalog"),
            up => up.CreateIndex("IX_Note", ExistingTable, "Note", Schema, unique: true)));

        risky.ShouldBe(["CreateIndex IX_Note on translation.Translations"]);
    }

    [Fact]
    public void RiskyOperationsOf_NewTableNextToAnOldOneInTheSameSchema_StillFindsTheOldOne()
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(
            CreateNewTable,
            up => up.CreateIndex("IX_Note", ExistingTable, "Note", Schema, unique: true)));

        risky.ShouldBe(["CreateIndex IX_Note on translation.Translations"]);
    }

    [Fact]
    public void RiskyOperationsOf_ForeignKeyFromAnOldTableToANewOne_FindsIt()
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(
            CreateNewTable,
            up => up.AddForeignKey("FK_Glossary", ExistingTable, "GlossaryId", NewTable, Schema, Schema, "Id")));

        risky.ShouldBe(["AddForeignKey FK_Glossary on translation.Translations"]);
    }

    [Fact]
    public void RiskyOperationsOf_TableDroppedAndCreatedAgain_FindsTheDrop()
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(
            up => up.DropTable(NewTable, Schema),
            CreateNewTable));

        risky.ShouldBe(["DropTable on translation.Glossaries"]);
    }

    [Fact]
    public void RiskyOperationsOf_IndexOnTheOldTableBeforeItsNameIsUsedAgain_FindsBoth()
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(
            up => up.CreateIndex("IX_Note", NewTable, "Note", Schema, unique: true),
            up => up.RenameTable(NewTable, Schema, "OldGlossaries", Schema),
            CreateNewTable));

        risky.ShouldBe(["CreateIndex IX_Note on translation.Glossaries", "RenameTable on translation.Glossaries"]);
    }

    [Fact]
    public void RiskyOperationsOf_OperationNobodyKnows_FindsItOnANewTableToo()
    {
        IReadOnlyList<string> risky = MigrationSafety.RiskyOperationsOf(Build(
            CreateNewTable,
            up => up.Operations.Add(new SplitTableOperation { Schema = Schema, Table = NewTable })));

        risky.ShouldBe(["SplitTable on translation.Glossaries"]);
    }

    [Theory]
    [InlineData("    // MIGRATION-SAFETY: acknowledged — contract step of #123")]
    [InlineData("\t/// MIGRATION-SAFETY: acknowledged. This rewrites existing data")]
    [InlineData("//MIGRATION-SAFETY:acknowledged - 3 rows on prod")]
    [InlineData("using System;\r\n// MIGRATION-SAFETY: acknowledged — reason\r\nnamespace X;")]
    public void IsAcknowledged_CommentWithAReason_IsTrue(string source)
    {
        bool acknowledged = MigrationSafety.IsAcknowledged(source);

        acknowledged.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("// MIGRATION-SAFETY: acknowledged")]
    [InlineData("// MIGRATION-SAFETY: acknowledged —")]
    [InlineData("// MIGRATION-SAFETY: acknowledged —\n// the reason is on the next line")]
    [InlineData("// MIGRATION-SAFETY: acknowledged —\r\n// the reason is on the next line")]
    [InlineData(MigrationSafety.AcknowledgmentLine)]
    [InlineData("// not MIGRATION-SAFETY: acknowledged — see #123")]
    [InlineData("string note = \"MIGRATION-SAFETY: acknowledged — not a comment\";")]
    [InlineData("string note = \"// MIGRATION-SAFETY: acknowledged — not a comment\";")]
    [InlineData("    MIGRATION-SAFETY: acknowledged — a line of a SQL text, not a comment")]
    [InlineData("// acknowledged — see #123")]
    [InlineData("// MIGRATION-SAFETY: not acknowledged — see #123")]
    [InlineData("// MIGRATION-SAFETY: acknowledgedd")]
    [InlineData("migrationBuilder.Sql(sql); // MIGRATION-SAFETY: acknowledged — not on a line of its own")]
    public void IsAcknowledged_NoCommentOrNoReason_IsFalse(string? source)
    {
        bool acknowledged = MigrationSafety.IsAcknowledged(source);

        acknowledged.ShouldBeFalse();
    }

    [Fact]
    public void ViolationsOf_RiskyMigrationWithAReason_FindsNothing()
    {
        ProductionMigration migration = RiskyMigration("// MIGRATION-SAFETY: acknowledged — contract step of #123");

        IReadOnlyList<string> violations = MigrationSafety.ViolationsOf(migration);

        violations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("// no reason here")]
    [InlineData(null)]
    public void ViolationsOf_RiskyMigrationWithoutAReason_NamesTheMigrationTheOperationAndTheTable(string? source)
    {
        ProductionMigration migration = RiskyMigration(source);

        IReadOnlyList<string> violations = MigrationSafety.ViolationsOf(migration);

        violations.ShouldBe(["Some.Persistence, 20270101000000_DropNote: DropColumn Note on translation.Translations"]);
    }

    [Fact]
    public void Report_AnyViolation_ShowsItAndTheLineToAdd()
    {
        string report = MigrationSafety.Report(["Some.Persistence, 20270101000000_DropNote: DropColumn Note on translation.Translations"]);

        report.ShouldSatisfyAllConditions(
            () => report.ShouldContain("Some.Persistence, 20270101000000_DropNote: DropColumn Note on translation.Translations"),
            () => report.ShouldContain("// MIGRATION-SAFETY: acknowledged — <reason>"));
    }

    private static List<MigrationOperation> Build(params Action<MigrationBuilder>[] steps)
    {
        MigrationBuilder up = new(Provider);
        foreach (Action<MigrationBuilder> step in steps)
        {
            step(up);
        }

        return up.Operations;
    }

    private static void CreateNewTable(MigrationBuilder up) => up.CreateTable(NewTable, NewTableColumns, schema: Schema);

    private static object NewTableColumns(ColumnsBuilder table) => new { Id = table.Column<Guid>("uuid") };

    private static ProductionMigration RiskyMigration(string? source) => new(
        "Some.Persistence",
        "20270101000000_DropNote",
        Build(up => up.DropColumn("Note", ExistingTable, Schema)),
        source);

    private sealed class SplitTableOperation : MigrationOperation, ITableMigrationOperation
    {
        public string? Schema { get; init; }

        public required string Table { get; init; }
    }

    [Migration("20270101000000_PostgresOnly")]
    private sealed class PostgresOnlyMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == Provider)
            {
                migrationBuilder.DropTable(ExistingTable, Schema);
            }
        }
    }

    private sealed class MigrationWithNoAttribute : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropTable(ExistingTable, Schema);
    }
}

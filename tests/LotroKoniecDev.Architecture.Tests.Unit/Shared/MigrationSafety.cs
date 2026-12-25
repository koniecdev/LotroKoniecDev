using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace LotroKoniecDev.Architecture.Tests.Unit.Shared;

/// <summary>
/// Which migration operations need a written reason (ADR-0023 §4). It knows the safe ones, and every
/// other operation is risky, so one that nobody thought of is stopped. The ADR lists what passes on
/// purpose although it has a cost.
/// </summary>
internal static partial class MigrationSafety
{
    internal const string AcknowledgmentLine = "// MIGRATION-SAFETY: acknowledged — <reason>";

    /// <summary>One line for each risky operation of a migration that has no written reason.</summary>
    internal static IReadOnlyList<string> ViolationsOf(ProductionMigration migration) =>
        IsAcknowledged(migration.Source)
            ? []
            : RiskyOperationsOf(migration.Operations)
                .Select(operation => $"{migration.Project}, {migration.Id}: {operation}")
                .ToList();

    internal static IReadOnlyList<string> RiskyOperationsOf(IReadOnlyList<MigrationOperation> operations)
    {
        HashSet<(string? Schema, string Table)> newTables = [];
        List<string> risky = [];

        foreach (MigrationOperation operation in operations)
        {
            if (!IsSafe(operation, newTables))
            {
                risky.Add(Describe(operation));
            }

            if (operation is CreateTableOperation createTable)
            {
                newTables.Add((createTable.Schema, createTable.Name));
            }
        }

        return risky;
    }

    internal static bool IsAcknowledged(string? source) =>
        source is not null && AcknowledgmentWithReason().IsMatch(source);

    internal static string Report(IEnumerable<string> violations) =>
        "A deploy runs these on live tables while the previous release still works on them (ADR-0023). " +
        $"Make the change safe, or say why it is right on a line of its own in the migration file: {AcknowledgmentLine}" +
        ViolationReport.Format(violations);

    private static bool IsSafe(MigrationOperation operation, HashSet<(string? Schema, string Table)> newTables) =>
        operation switch
        {
            CreateTableOperation or EnsureSchemaOperation => true,
            AddColumnOperation addColumn => IsOnANewTable(addColumn, newTables) || FitsExistingRows(addColumn),
            CreateIndexOperation createIndex => !createIndex.IsUnique || IsOnANewTable(createIndex, newTables),
            AddUniqueConstraintOperation addUnique => IsOnANewTable(addUnique, newTables),
            AddCheckConstraintOperation addCheck => IsOnANewTable(addCheck, newTables),
            AddPrimaryKeyOperation addPrimaryKey => IsOnANewTable(addPrimaryKey, newTables),
            AddForeignKeyOperation addForeignKey => IsOnANewTable(addForeignKey, newTables),
            _ => false,
        };

    private static bool IsOnANewTable(
        ITableMigrationOperation operation,
        HashSet<(string? Schema, string Table)> newTables) =>
        newTables.Contains((operation.Schema, operation.Table));

    /// <summary>
    /// An annotation can change the SQL in a way the other properties do not show: a generated
    /// <c>tsvector</c> column looks like a plain nullable one.
    /// </summary>
    private static bool FitsExistingRows(AddColumnOperation addColumn) =>
        !addColumn.GetAnnotations().Any()
        && addColumn.ComputedColumnSql is null
        && (addColumn.IsNullable || addColumn.DefaultValue is not null || addColumn.DefaultValueSql is not null);

    private static string Describe(MigrationOperation operation)
    {
        string kind = operation.GetType().Name.Replace("Operation", string.Empty, StringComparison.Ordinal);
        (string? schema, string? table) = operation switch
        {
            ITableMigrationOperation onTable => (onTable.Schema, onTable.Table),
            DropIndexOperation dropIndex => (dropIndex.Schema, dropIndex.Table),
            RenameIndexOperation renameIndex => (renameIndex.Schema, renameIndex.Table),
            _ => (null, null),
        };

        string? name = NameOf(operation);
        string subject = name is null || name == table ? kind : $"{kind} {name}";

        return table is null ? $"{subject} (no table)" : $"{subject} on {Qualify(schema, table)}";
    }

    /// <summary>
    /// The column, index or constraint. EF has no interface for this name, so it is read by reflection.
    /// </summary>
    private static string? NameOf(MigrationOperation operation) =>
        operation.GetType().GetProperty("Name")?.GetValue(operation) as string;

    private static string Qualify(string? schema, string table) => schema is null ? table : $"{schema}.{table}";

    /// <summary>
    /// The reason starts on the same line. <c>&lt;</c> cannot start it, so the sample line pasted as it
    /// is does not count.
    /// </summary>
    [GeneratedRegex(@"^[ \t]*///?[ \t]*MIGRATION-SAFETY:[ \t]*acknowledged[^\w\r\n<]+\w", RegexOptions.Multiline)]
    private static partial Regex AcknowledgmentWithReason();
}

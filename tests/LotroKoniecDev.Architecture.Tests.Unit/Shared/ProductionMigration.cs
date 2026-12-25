using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace LotroKoniecDev.Architecture.Tests.Unit.Shared;

/// <summary>
/// One EF migration: the operations its <c>Up()</c> runs, and the text of its file. The text is
/// <see langword="null"/> when no migration file has its id.
/// </summary>
internal sealed record ProductionMigration(
    string Project,
    string Id,
    IReadOnlyList<MigrationOperation> Operations,
    string? Source);

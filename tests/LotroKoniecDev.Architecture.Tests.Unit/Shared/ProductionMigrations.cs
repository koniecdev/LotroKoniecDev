using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;

namespace LotroKoniecDev.Architecture.Tests.Unit.Shared;

/// <summary>
/// Every EF migration of the production assemblies, read the way EF reads it: the class is created and
/// its <c>Up()</c> builds the operations. No database is needed.
/// </summary>
/// <remarks>
/// The project file embeds every migration file under a <c>Migrations</c> folder of <c>src/</c>, and a
/// resource is named by its migration id. So a file that no loaded migration matches can be found,
/// whatever project it is in.
/// </remarks>
internal static class ProductionMigrations
{
    private const string NpgsqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    internal static IReadOnlyList<string> FileIds { get; } =
        typeof(ProductionMigrations).Assembly.GetManifestResourceNames();

    internal static IReadOnlyList<ProductionMigration> All { get; } = Of(ProductionTypes.All);

    internal static IReadOnlyList<ProductionMigration> Of(IEnumerable<Type> types) =>
        types
            .Where(type => type.IsSubclassOf(typeof(Migration)) && !type.IsAbstract)
            .Select(type => (Type: type, type.GetCustomAttribute<MigrationAttribute>()?.Id))
            .Where(migration => migration.Id is not null)
            .Select(migration => Load(migration.Type, migration.Id!))
            .ToList();

    private static ProductionMigration Load(Type type, string id)
    {
        Migration migration = (Migration)Activator.CreateInstance(type)!;
        migration.ActiveProvider = NpgsqlProvider;

        return new ProductionMigration(type.Assembly.GetName().Name!, id, migration.UpOperations, ReadSource(id));
    }

    private static string? ReadSource(string id)
    {
        using Stream? file = typeof(ProductionMigrations).Assembly.GetManifestResourceStream(id);
        if (file is null)
        {
            return null;
        }

        using StreamReader reader = new(file);
        return reader.ReadToEnd();
    }
}

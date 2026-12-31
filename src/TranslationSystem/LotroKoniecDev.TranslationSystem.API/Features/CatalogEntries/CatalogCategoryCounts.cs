using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The categories we have right now, for the start page, the zone filter of the list and the notices of an import
/// (spec 0008). About 1,500 rows, read in 4 to 80 ms on a quarter of a CPU.
/// </summary>
internal static class CatalogCategoryCounts
{
    /// <summary>
    /// The kinds that stand on the start page. Another kind stays out: its categories are no places of the game,
    /// and the items alone would make this read four times bigger (#374).
    /// </summary>
    private static readonly string[] Kinds = [nameof(CatalogKind.Quest), nameof(CatalogKind.Deed)];

    public static Task<List<CatalogCategoryCount>> ReadAsync(
        IApplicationReadDbContext readDbContext,
        CancellationToken cancellationToken) =>
        readDbContext.CatalogEntries
            .Where(entry => Kinds.Contains(entry.Kind) && entry.Category != null)
            .GroupBy(
                entry => new { entry.Kind, entry.Category, entry.Level },
                (group, entries) => new CatalogCategoryCount(group.Kind, group.Category!, group.Level, entries.Count()))
            .ToListAsync(cancellationToken);
}

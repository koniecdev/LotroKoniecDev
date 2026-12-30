using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The progress of every catalog entry, by its stored kind and its DID, because an import gives each entry a new
/// id (ADR-0086 §3). Only the progress filter and the progress sort read it, so they can be a few seconds behind
/// an approval (#1968). The numbers an answer shows are always counted live.
/// </summary>
internal sealed class CatalogProgressSnapshot
    : HeldSnapshot<IReadOnlyDictionary<(string Kind, int Did), CatalogEntryCounts>>
{
    public CatalogProgressSnapshot(IServiceScopeFactory serviceScopeFactory, IHostApplicationLifetime applicationLifetime)
        : base(serviceScopeFactory, applicationLifetime)
    {
    }

    protected override async Task<IReadOnlyDictionary<(string Kind, int Did), CatalogEntryCounts>> CountAsync(
        IApplicationReadDbContext readDbContext,
        CancellationToken cancellationToken) =>
        await CatalogEntryProgress
            .CountedIn(readDbContext, readDbContext.CatalogEntries)
            .Select(row => new { row.Entry.Kind, row.Entry.Did, row.Approved, row.TotalSlots })
            .ToDictionaryAsync(
                row => (row.Kind, row.Did),
                row => new CatalogEntryCounts(row.Approved, row.TotalSlots),
                cancellationToken);
}

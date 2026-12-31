using System.Diagnostics;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The progress of the whole catalog. An entry stands under its stored kind and its DID, because an import gives it
/// a new id (ADR-0086 §3). The progress filter, the progress sort and the start page read it, so they can be a few
/// seconds behind an approval (#1968, #1974). The numbers of the list and of an entry are always counted live.
/// </summary>
internal sealed partial class CatalogProgressSnapshot : HeldSnapshot<CatalogProgressNumbers>
{
    private readonly ILogger<CatalogProgressSnapshot> _logger;

    public CatalogProgressSnapshot(
        IServiceScopeFactory serviceScopeFactory,
        IHostApplicationLifetime applicationLifetime,
        ILogger<CatalogProgressSnapshot> logger)
        : base(serviceScopeFactory, applicationLifetime)
    {
        _logger = logger;
    }

    protected override async Task<CatalogProgressNumbers> CountAsync(
        IApplicationReadDbContext readDbContext,
        CancellationToken cancellationToken)
    {
        long startedAt = Stopwatch.GetTimestamp();
        var entries = await CatalogEntryProgress
            .CountedIn(readDbContext, readDbContext.CatalogEntries)
            .Select(row => new { row.Entry.Kind, row.Entry.Did, row.Entry.Category, row.Approved, row.TotalSlots })
            .ToListAsync(cancellationToken);
        LogCounted(_logger, entries.Count, (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);

        return new CatalogProgressNumbers(
            entries.ToDictionary(
                entry => (entry.Kind, entry.Did),
                entry => new CatalogEntryCounts(entry.Approved, entry.TotalSlots)),
            entries
                .Where(entry => entry.Category is not null)
                .GroupBy(
                    entry => (entry.Kind, Category: entry.Category!),
                    (category, ofTheCategory) => (
                        Category: category,
                        Counts: ofTheCategory.Aggregate(
                            new CatalogEntryCounts(Approved: 0, TotalSlots: 0),
                            (sum, entry) => new CatalogEntryCounts(sum.Approved + entry.Approved, sum.TotalSlots + entry.TotalSlots))))
                .ToDictionary(counted => counted.Category, counted => counted.Counts));
    }

    [LoggerMessage(EventId = EventIds.CatalogProgressCounted, Level = LogLevel.Information, Message = "Progress of {EntryCount} catalog entries counted in {CountMs} ms")]
    private static partial void LogCounted(ILogger logger, int entryCount, long countMs);
}

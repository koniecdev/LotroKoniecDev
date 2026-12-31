using System.Diagnostics;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;

/// <summary>
/// The progress of every catalog entry, by its stored kind and its DID, because an import gives each entry a new
/// id (ADR-0086 §3). Only the progress filter and the progress sort read it, so they can be a few seconds behind
/// an approval (#1968). The numbers an answer shows are always counted live.
/// </summary>
internal sealed partial class CatalogProgressSnapshot
    : HeldSnapshot<IReadOnlyDictionary<(string Kind, int Did), CatalogEntryCounts>>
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

    protected override async Task<IReadOnlyDictionary<(string Kind, int Did), CatalogEntryCounts>> CountAsync(
        IApplicationReadDbContext readDbContext,
        CancellationToken cancellationToken)
    {
        long startedAt = Stopwatch.GetTimestamp();
        Dictionary<(string Kind, int Did), CatalogEntryCounts> counts = await CatalogEntryProgress
            .CountedIn(readDbContext, readDbContext.CatalogEntries)
            .Select(row => new { row.Entry.Kind, row.Entry.Did, row.Approved, row.TotalSlots })
            .ToDictionaryAsync(
                row => (row.Kind, row.Did),
                row => new CatalogEntryCounts(row.Approved, row.TotalSlots),
                cancellationToken);
        LogCounted(_logger, counts.Count, (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);

        return counts;
    }

    [LoggerMessage(EventId = EventIds.CatalogProgressCounted, Level = LogLevel.Information, Message = "Progress of {EntryCount} catalog entries counted in {CountMs} ms")]
    private static partial void LogCounted(ILogger logger, int entryCount, long countMs);
}

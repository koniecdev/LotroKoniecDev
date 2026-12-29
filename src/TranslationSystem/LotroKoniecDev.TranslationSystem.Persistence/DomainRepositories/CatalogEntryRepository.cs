using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Persistence.Configurations;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DomainRepositories;

internal sealed class CatalogEntryRepository : ICatalogEntryRepository
{
    private static readonly string AnalyzeSql =
        $"""
         ANALYZE "{DatabaseSchemas.Translation}"."{CatalogEntryConfiguration.TableName}", "{DatabaseSchemas.Translation}"."{CatalogTextSlotConfiguration.TableName}"
         """;

    private readonly ApplicationWriteDbContext _dbContext;

    public void InsertRange(IEnumerable<CatalogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _dbContext.CatalogEntries.AddRange(entries);
    }

    public async Task DeleteByKindAsync(CatalogKind kind, CancellationToken cancellationToken)
    {
        await _dbContext.CatalogEntries
            .Where(entry => entry.Kind == kind)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<int> CountMatchedSlotsAsync(CatalogKind kind, CancellationToken cancellationToken)
    {
        int count = await _dbContext.CatalogTextSlots
            .CountAsync(
                slot => _dbContext.CatalogEntries.Any(entry => entry.Id == slot.EntryId && entry.Kind == kind)
                    && _dbContext.Translations.Any(translation =>
                        translation.FragmentKey.FileId == slot.FragmentKey.FileId
                        && translation.FragmentKey.GossipId == slot.FragmentKey.GossipId
                        && translation.RemovedInVersion == null),
                cancellationToken);

        return count;
    }

    public async Task RefreshQueryPlannerStatisticsAsync(CancellationToken cancellationToken)
    {
        await _dbContext.Database.ExecuteSqlRawAsync(AnalyzeSql, cancellationToken);
    }

    public CatalogEntryRepository(ApplicationWriteDbContext dbContext)
    {
        _dbContext = dbContext;
    }
}

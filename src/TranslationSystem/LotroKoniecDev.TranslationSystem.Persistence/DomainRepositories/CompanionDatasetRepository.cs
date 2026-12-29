using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Persistence.Configurations;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DomainRepositories;

internal sealed class CompanionDatasetRepository
    : GenericRepository<CompanionDataset, CompanionDatasetId>, ICompanionDatasetRepository
{
    /// <summary>
    /// The mode conflicts with itself and with every write of the table, not with a read. Only the import
    /// writes this table, so nothing else waits.
    /// </summary>
    private static readonly string LockSql =
        $"""
         LOCK TABLE "{DatabaseSchemas.Translation}"."{CompanionDatasetConfiguration.TableName}" IN SHARE ROW EXCLUSIVE MODE
         """;

    /// <summary>
    /// The import before this one may take minutes on a slow database, and the default of 30 s would end the wait.
    /// The retrying strategy takes the end of a wait for a short fault, so it waits up to four times in all.
    /// </summary>
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(5);

    public async Task WaitForOtherImportsAsync(CancellationToken cancellationToken)
    {
        // EF puts the default back when the pooled context is returned.
        DbContext.Database.SetCommandTimeout(CommandTimeout);

        await DbContext.Database.ExecuteSqlRawAsync(LockSql, cancellationToken);
    }

    public CompanionDatasetRepository(ApplicationWriteDbContext db) : base(db)
    {
    }
}

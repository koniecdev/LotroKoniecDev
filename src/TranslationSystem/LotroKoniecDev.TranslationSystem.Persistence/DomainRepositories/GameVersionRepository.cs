using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DomainRepositories;

internal sealed class GameVersionRepository : GenericRepository<GameVersion, GameVersionId>, IGameVersionRepository
{
    public GameVersionRepository(ApplicationWriteDbContext db) : base(db)
    {
    }

    public async Task<IReadOnlyList<GameVersion>> GetAllAsync(CancellationToken cancellationToken)
    {
        List<GameVersion> versions = await DbContext.GameVersions.ToListAsync(cancellationToken);

        return versions;
    }

    public async Task<IReadOnlyList<GameVersion>> GetUnprocessedOlderThanAsync(
        LotroNotationVersion version,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);

        List<GameVersion> unprocessedVersions = await DbContext.GameVersions
            .Where(gameVersion => gameVersion.Status == GameVersionStatus.Unprocessed)
            .ToListAsync(cancellationToken);

        // In memory, because the column is text and SQL would put 48.10 before 48.9.
        return [.. unprocessedVersions.Where(gameVersion => gameVersion.LotroNotationVersion < version)];
    }
}

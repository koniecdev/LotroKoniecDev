using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Progress;

/// <summary>
/// The home page numbers. A visitor must not wake the sleeping database, so they are held in memory (#1954,
/// ADR-0021).
/// </summary>
internal sealed class PublicProgressSnapshot : HeldSnapshot<PublicProgressResponse>
{
    public PublicProgressSnapshot(IServiceScopeFactory serviceScopeFactory, IHostApplicationLifetime applicationLifetime)
        : base(serviceScopeFactory, applicationLifetime)
    {
    }

    protected override async Task<PublicProgressResponse> CountAsync(
        IApplicationReadDbContext readDbContext,
        CancellationToken cancellationToken)
    {
        Dictionary<TranslationStatus, int> countByStatus = await readDbContext.Translations
            .Where(translation => translation.RemovedInVersion == null)
            .GroupBy(translation => translation.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Status, group => group.Count, cancellationToken);

        // A row with nothing to translate is no work, so no number here counts it (#1421).
        int nothingToTranslate = countByStatus.GetValueOrDefault(TranslationStatus.NothingToTranslate);
        int total = countByStatus.Values.Sum() - nothingToTranslate;
        int approved = countByStatus.GetValueOrDefault(TranslationStatus.Approved);

        // The same three statuses as the dashboard stats.
        int translated =
            countByStatus.GetValueOrDefault(TranslationStatus.Draft)
            + approved
            + countByStatus.GetValueOrDefault(TranslationStatus.NeedsReview);

        // An unprocessed or superseded version says nothing about what is distributed.
        List<string> processedVersions = await readDbContext.GameVersions
            .Where(gameVersion => gameVersion.Status == GameVersionStatus.Processed)
            .Select(gameVersion => gameVersion.LotroNotationVersion)
            .ToListAsync(cancellationToken);

        // In memory, because the column is text and SQL would put 48.10 before 48.9.
        LotroNotationVersion? currentGameVersion = processedVersions
            .Select(processedVersion => LotroNotationVersion.Create(processedVersion).Value)
            .Max();

        return new PublicProgressResponse(
            Total: total,
            Translated: translated,
            Approved: approved,
            CurrentGameVersion: currentGameVersion?.Value);
    }
}

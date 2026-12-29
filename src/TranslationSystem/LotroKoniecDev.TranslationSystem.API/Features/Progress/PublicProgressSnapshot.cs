using LotroKoniecDev.TranslationSystem.Contracts.Progress;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Progress;

/// <summary>
/// The home page numbers, held in memory with no time limit (#1954, ADR-0021). The database sleeps after
/// five quiet minutes, and a visitor must not wake it. So the rebuild worker counts again after a write that
/// changes a number, while the database is awake. A visitor counts only when nothing is held yet, right after
/// a start.
/// </summary>
/// <remarks>
/// No HybridCache: there a count that began before a commit can end last and replace the newer numbers.
/// Here one count runs at a time, so the last one to begin is also the last one stored.
/// </remarks>
internal sealed class PublicProgressSnapshot
{
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly CancellationToken _applicationStopped;
    private readonly SemaphoreSlim _countGate = new(1, 1);

    private PublicProgressResponse? _held;

    public async Task<PublicProgressResponse> GetAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _held) is { } held)
        {
            return held;
        }

        await _countGate.WaitAsync(cancellationToken);
        try
        {
            // Only the wait follows the visitor's token: a count cut short by a visitor who left would make
            // the next one start again.
            return Volatile.Read(ref _held) ?? await CountAndHoldAsync(_applicationStopped);
        }
        finally
        {
            _countGate.Release();
        }
    }

    /// <summary>
    /// Always counts. The held numbers change only when the count succeeds.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await _countGate.WaitAsync(cancellationToken);
        try
        {
            await CountAndHoldAsync(cancellationToken);
        }
        finally
        {
            _countGate.Release();
        }
    }

    /// <summary>
    /// For the integration tests, which truncate the tables under a running host.
    /// </summary>
    internal void Clear() => Volatile.Write(ref _held, null);

    public PublicProgressSnapshot(IServiceScopeFactory serviceScopeFactory, IHostApplicationLifetime applicationLifetime)
    {
        _serviceScopeFactory = serviceScopeFactory;
        _applicationStopped = applicationLifetime.ApplicationStopped;
    }

    private async Task<PublicProgressResponse> CountAndHoldAsync(CancellationToken cancellationToken)
    {
        PublicProgressResponse counted = await CountAsync(cancellationToken);
        Volatile.Write(ref _held, counted);

        return counted;
    }

    private async Task<PublicProgressResponse> CountAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _serviceScopeFactory.CreateAsyncScope();
        IApplicationReadDbContext readDbContext =
            scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();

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

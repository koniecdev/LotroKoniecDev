using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;

namespace LotroKoniecDev.TranslationSystem.API.Common;

/// <summary>
/// Counted numbers, held in memory with no time limit (#1954, #1968, ADR-0021). The database sleeps after five
/// quiet minutes, so the rebuild worker counts again after a write that changes a number, while the database is
/// awake. A request counts only when nothing is held yet, right after a start.
/// </summary>
/// <remarks>
/// No HybridCache: there a count that began before a commit can end last and replace the newer numbers.
/// Here one count runs at a time, so the last one to begin is also the last one stored.
/// </remarks>
internal abstract class HeldSnapshot<TNumbers>
    where TNumbers : class
{
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly CancellationToken _applicationStopped;
    private readonly SemaphoreSlim _countGate = new(1, 1);

    private TNumbers? _held;

    public async Task<TNumbers> GetAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _held) is { } held)
        {
            return held;
        }

        await _countGate.WaitAsync(cancellationToken);
        try
        {
            // Only the wait follows the caller's token: a count cut short by a caller who left would make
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
    public async Task<TNumbers> RefreshAsync(CancellationToken cancellationToken)
    {
        await _countGate.WaitAsync(cancellationToken);
        try
        {
            return await CountAndHoldAsync(cancellationToken);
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

    protected HeldSnapshot(IServiceScopeFactory serviceScopeFactory, IHostApplicationLifetime applicationLifetime)
    {
        _serviceScopeFactory = serviceScopeFactory;
        _applicationStopped = applicationLifetime.ApplicationStopped;
    }

    protected abstract Task<TNumbers> CountAsync(
        IApplicationReadDbContext readDbContext,
        CancellationToken cancellationToken);

    private async Task<TNumbers> CountAndHoldAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = _serviceScopeFactory.CreateAsyncScope();
        TNumbers counted = await CountAsync(
            scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>(),
            cancellationToken);
        Volatile.Write(ref _held, counted);

        return counted;
    }
}

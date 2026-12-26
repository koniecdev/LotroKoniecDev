using System.Data.Common;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// Throws the transient error of a lost commit answer once, after the first commit that changes translations
/// landed or before it. No other commit counts, such as the caller's first-save provisioning.
/// </summary>
internal sealed class LoseTheFirstCommit : DbTransactionInterceptor
{
    private readonly bool _afterTheCommit;
    private int _commits;

    public int Commits => _commits;

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (WritesTranslations(eventData.Context)
            && Interlocked.Increment(ref _commits) == 1
            && !_afterTheCommit)
        {
            throw new NpgsqlException("The connection broke before the commit.", new TimeoutException());
        }

        return await base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
    }

    public override async Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        if (_afterTheCommit && WritesTranslations(eventData.Context) && _commits == 1)
        {
            throw new NpgsqlException("The answer to the commit was lost.", new TimeoutException());
        }
    }

    public LoseTheFirstCommit(bool afterTheCommit)
    {
        _afterTheCommit = afterTheCommit;
    }

    // The write accepts its changes only after the commit, so they are still Modified here.
    private static bool WritesTranslations(DbContext? context) =>
        context is not null
        && context.ChangeTracker.Entries<Translation>().Any(entry => entry.State == EntityState.Modified);
}

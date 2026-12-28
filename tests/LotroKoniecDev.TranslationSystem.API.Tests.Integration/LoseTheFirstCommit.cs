using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// Throws the transient error of a lost commit answer once, after the tested write's commit landed or before it.
/// Only a commit that <c>isTheWrite</c> accepts counts, not the caller's first-save provisioning.
/// </summary>
internal sealed class LoseTheFirstCommit : DbTransactionInterceptor
{
    private readonly bool _afterTheCommit;
    private readonly Func<DbContext, bool> _isTheWrite;
    private int _commits;

    public int Commits => _commits;

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        if (IsTheWrite(eventData.Context)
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
        if (_afterTheCommit && IsTheWrite(eventData.Context) && _commits == 1)
        {
            throw new NpgsqlException("The answer to the commit was lost.", new TimeoutException());
        }
    }

    public LoseTheFirstCommit(bool afterTheCommit, Func<DbContext, bool> isTheWrite)
    {
        _afterTheCommit = afterTheCommit;
        _isTheWrite = isTheWrite;
    }

    private bool IsTheWrite(DbContext? context) => context is not null && _isTheWrite(context);
}

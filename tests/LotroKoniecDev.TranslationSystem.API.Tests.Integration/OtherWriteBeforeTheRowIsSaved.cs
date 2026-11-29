using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// Commits another write once, right before a request saves its change of one row, as a parallel request
/// would after this one read the row. The request then meets a moved concurrency token (ADR-0078 §6).
/// The other write must use a context without this interceptor.
/// </summary>
internal sealed class OtherWriteBeforeTheRowIsSaved : SaveChangesInterceptor
{
    private readonly TranslationId _rowId;
    private readonly Func<CancellationToken, Task> _otherWrite;
    private int _ran;

    public bool Ran => _ran == 1;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        bool writesTheRow = eventData.Context!.ChangeTracker.Entries<Translation>()
            .Any(entry => entry.State == EntityState.Modified && entry.Entity.Id == _rowId);
        if (writesTheRow && Interlocked.Exchange(ref _ran, 1) == 0)
        {
            await _otherWrite(cancellationToken);
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public OtherWriteBeforeTheRowIsSaved(Guid rowId, Func<CancellationToken, Task> otherWrite)
    {
        _rowId = TranslationId.FromValue(rowId);
        _otherWrite = otherWrite;
    }
}

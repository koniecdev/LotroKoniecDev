using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// Commits another write once, right before a request saves its change of a row, as a parallel request
/// would after this one read the row. The request then meets a moved concurrency token (ADR-0078 §6).
/// The other write must use a context without this interceptor.
/// </summary>
internal sealed class OtherWriteBeforeTheRowIsSaved : SaveChangesInterceptor
{
    private readonly Func<DbContext, bool> _savesTheRow;
    private readonly Func<CancellationToken, Task> _otherWrite;
    private int _ran;

    public bool Ran => _ran == 1;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (_savesTheRow(eventData.Context!) && Interlocked.Exchange(ref _ran, 1) == 0)
        {
            await _otherWrite(cancellationToken);
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public OtherWriteBeforeTheRowIsSaved(Guid rowId, Func<CancellationToken, Task> otherWrite)
    {
        TranslationId translationId = TranslationId.FromValue(rowId);
        _savesTheRow = context => context.ChangeTracker.Entries<Translation>()
            .Any(entry => entry.State == EntityState.Modified && entry.Entity.Id == translationId);
        _otherWrite = otherWrite;
    }

    public OtherWriteBeforeTheRowIsSaved(Func<DbContext, bool> savesTheRow, Func<CancellationToken, Task> otherWrite)
    {
        _savesTheRow = savesTheRow;
        _otherWrite = otherWrite;
    }

    public OtherWriteBeforeTheRowIsSaved(GlossaryEntryId entryId, Func<CancellationToken, Task> otherWrite)
    {
        _savesTheRow = context => context.ChangeTracker.Entries<GlossaryEntry>()
            .Any(entry => entry.State == EntityState.Modified && entry.Entity.Id == entryId);
        _otherWrite = otherWrite;
    }
}

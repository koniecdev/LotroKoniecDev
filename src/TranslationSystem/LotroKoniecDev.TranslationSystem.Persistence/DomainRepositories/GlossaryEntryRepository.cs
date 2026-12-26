using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DomainRepositories;

internal sealed class GlossaryEntryRepository : GenericRepository<GlossaryEntry, GlossaryEntryId>, IGlossaryEntryRepository
{
    public GlossaryEntryRepository(ApplicationWriteDbContext db) : base(db)
    {
    }

    public async Task<bool> ExistsPairAsync(
        GlossaryEnglishTerm englishTerm,
        GlossaryPolishTerm polishTerm,
        GlossaryEntryId? exceptId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(englishTerm);
        ArgumentNullException.ThrowIfNull(polishTerm);

        string matchText = GlossaryTermText.LiteralOf(englishTerm.Value);

        bool exists = await DbContext.GlossaryEntries
            .AnyAsync(
                entry => !entry.IsRemoved
                         && entry.MatchText == matchText
                         && entry.PolishTerm == polishTerm
                         && entry.Id != exceptId,
                cancellationToken);

        return exists;
    }
}

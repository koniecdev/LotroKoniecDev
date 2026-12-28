using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Repositories;

public interface IGlossaryEntryRepository : IRepository<GlossaryEntry, GlossaryEntryId>
{
    /// <summary>
    /// Whether another entry that is not removed has the same pair. The English ignores letter case, because
    /// <paramref name="englishTerm"/> is compared by its match text; the Polish is compared exactly.
    /// </summary>
    Task<bool> ExistsPairAsync(
        GlossaryEnglishTerm englishTerm,
        GlossaryPolishTerm polishTerm,
        GlossaryEntryId? exceptId,
        CancellationToken cancellationToken);
}

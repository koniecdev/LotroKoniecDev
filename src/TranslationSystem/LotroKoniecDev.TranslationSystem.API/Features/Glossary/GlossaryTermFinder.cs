using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// The glossary terms of one English text. The database picks the entries whose term is somewhere in the text,
/// and <see cref="GlossaryTermMatcher"/> keeps the ones that stand there as whole words.
/// </summary>
internal static class GlossaryTermFinder
{
    public static async Task<IReadOnlyList<GlossaryTermResponse>> FindInAsync(
        IApplicationReadDbContext readDbContext,
        string sourceText,
        CancellationToken cancellationToken)
    {
        string flatText = GlossaryTermText.Flatten(sourceText).ToLowerInvariant();

        List<GlossaryEntryReadModel> candidates = await readDbContext.GlossaryEntries
            .Where(entry => !entry.IsRemoved && flatText.Contains(entry.MatchText))
            .ToListAsync(cancellationToken);

        return
        [
            .. GlossaryTermMatcher.FindIn(flatText, candidates)
                .Select(entry => new GlossaryTermResponse(
                    entry.Id,
                    entry.EnglishTerm,
                    entry.PolishTerm,
                    entry.Note,
                    GlossaryOtherPolishForms.SplitForms(entry.OtherPolishForms),
                    entry.WarnsWhenMissing))
        ];
    }
}

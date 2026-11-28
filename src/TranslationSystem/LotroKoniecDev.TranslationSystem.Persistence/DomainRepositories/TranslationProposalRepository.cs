using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.Persistence.DomainRepositories;

internal sealed class TranslationProposalRepository
    : GenericRepository<TranslationProposal, TranslationProposalId>, ITranslationProposalRepository
{
    public TranslationProposalRepository(ApplicationWriteDbContext db) : base(db)
    {
    }

    public async Task<IReadOnlyList<TranslationProposal>> GetByIdsAsync(
        IReadOnlyCollection<TranslationProposalId> ids,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);

        if (ids.Count == 0)
        {
            return [];
        }

        List<TranslationProposal> proposals = await DbContext.Set<TranslationProposal>()
            .Where(proposal => ids.Contains(proposal.Id))
            .ToListAsync(cancellationToken);

        return proposals;
    }
}

using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Repositories;

public interface ITranslationProposalRepository : IRepository<TranslationProposal, TranslationProposalId>
{
    /// <summary>Tracked. Ids with no proposal are left out.</summary>
    Task<IReadOnlyList<TranslationProposal>> GetByIdsAsync(
        IReadOnlyCollection<TranslationProposalId> ids,
        CancellationToken cancellationToken);
}

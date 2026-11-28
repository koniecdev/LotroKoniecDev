using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>
/// The proposals of a handler test in memory, with the seed steps a test needs to give a row a waiting or a
/// live proposal through the domain, as the API does it (spec 0014).
/// </summary>
internal sealed class InMemoryTranslationProposalRepository : ITranslationProposalRepository
{
    private readonly List<TranslationProposal> _proposals = [];

    public IReadOnlyList<TranslationProposal> All => _proposals;

    public Task<IReadOnlyList<TranslationProposal>> GetByIdsAsync(
        IReadOnlyCollection<TranslationProposalId> ids,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TranslationProposal> found = [.. _proposals.Where(proposal => ids.Contains(proposal.Id))];
        return Task.FromResult(found);
    }

    public Task<Maybe<TranslationProposal>> GetByIdAsync(TranslationProposalId id, CancellationToken cancellationToken)
        => Task.FromResult(Maybe<TranslationProposal>.From(_proposals.SingleOrDefault(proposal => proposal.Id == id)));

    public Task<bool> ExistsAsync(TranslationProposalId id, CancellationToken cancellationToken)
        => Task.FromResult(_proposals.Any(proposal => proposal.Id == id));

    public void Insert(TranslationProposal aggregate) => _proposals.Add(aggregate);

    public void Remove(TranslationProposal aggregate) => _proposals.Remove(aggregate);

    /// <summary>A seed save: it replaces the row's waiting proposal, as the save does.</summary>
    public TranslationProposal Propose(Translation row, string text, TranslatorId author, DateTimeOffset at)
    {
        TranslationProposal? waiting = _proposals.SingleOrDefault(proposal => proposal.Id == row.WaitingProposalId);
        TranslationProposal proposal = row.Propose(text, author, TranslationProposalOrigin.Save, null, waiting, at).Value;
        _proposals.Add(proposal);
        return proposal;
    }

    /// <summary>A seed approve of the row's waiting proposal, from a page that showed the row as it is.</summary>
    public TranslationProposal ApproveWaiting(Translation row, TranslatorId approver, DateTimeOffset at)
    {
        TranslationProposal waiting = _proposals.Single(proposal => proposal.Id == row.WaitingProposalId);
        TranslationProposal? live = _proposals.SingleOrDefault(proposal => proposal.Id == row.LiveProposalId);
        Result<TranslationApproval> approval = row.Approve(waiting, live, row.UpdatedAt, approver, at);
        return approval.IsSuccess
            ? waiting
            : throw new InvalidOperationException($"The arrange step could not approve: {approval.Error.Code}.");
    }

    /// <summary>A save approved at once, so the row has a live text.</summary>
    public TranslationProposal ProposeAndApprove(
        Translation row, string text, TranslatorId author, TranslatorId approver, DateTimeOffset savedAt, DateTimeOffset approvedAt)
    {
        Propose(row, text, author, savedAt);
        return ApproveWaiting(row, approver, approvedAt);
    }
}

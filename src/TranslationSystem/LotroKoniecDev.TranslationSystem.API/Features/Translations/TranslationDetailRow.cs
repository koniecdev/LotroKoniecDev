using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// A translation's detail as read, with the state its links and its proposals depend on, so the Contracts
/// DTO stays free of it. A row the previous app revision wrote shows no proposals until #1388 reconciles
/// it: its pointers may be stale (spec 0014, "The deploy window").
/// </summary>
internal sealed record TranslationDetailRow(
    TranslationDetailResponse Response,
    TranslationProposalResponse? LiveProposal,
    TranslationProposalResponse? WaitingProposal,
    bool IsRemoved,
    DateTimeOffset? ProposalStampAt)
{
    public bool IsOutOfStep =>
        ProposalStamp.IsOutOfStep(ProposalStampAt, Response.UpdatedAt, Response.TranslatedText is not null);

    public TranslationDetailResponse ToResponse() =>
        IsOutOfStep
            ? Response
            : Response with { LiveProposal = LiveProposal, WaitingProposal = WaitingProposal };
}

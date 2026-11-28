using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// A list row as read, with the state its links, its place and its proposal depend on (spec 0014).
/// <see cref="ShownWrittenAt"/> is when the shown proposal (the waiting one, else the live one) was written:
/// the "Tylko moje" order.
/// </summary>
internal sealed record TranslationListRow(
    TranslationListItemResponse Item,
    TranslationProposalSummaryResponse? WaitingProposal,
    TranslationProposalSummaryResponse? LiveProposal,
    DateTimeOffset? ShownWrittenAt,
    DateTimeOffset? ProposalStampAt)
{
    public bool IsOutOfStep =>
        ProposalStamp.IsOutOfStep(ProposalStampAt, Item.UpdatedAt, Item.TranslatedText is not null);

    /// <summary>
    /// The waiting proposal, else the live one of a row in "Do ponownego sprawdzenia" (approve again); none
    /// on a row out of step, whose pointers may be stale.
    /// </summary>
    public TranslationProposalSummaryResponse? ProposalToApprove =>
        IsOutOfStep
            ? null
            : WaitingProposal ?? (Item.Status is TranslationStatus.NeedsReview ? LiveProposal : null);
}

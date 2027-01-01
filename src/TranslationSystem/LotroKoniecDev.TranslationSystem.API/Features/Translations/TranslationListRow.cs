using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// A list row as read, with the state its links, its place and its proposal depend on (spec 0014).
/// <see cref="ShownWrittenAt"/> is when the shown proposal (the waiting one, else the one sent back, else the
/// live one) was written: the "Tylko moje" order.
/// </summary>
internal sealed record TranslationListRow(
    TranslationListItemResponse Item,
    TranslationProposalSummaryResponse? WaitingProposal,
    TranslationProposalSummaryResponse? LiveProposal,
    DateTimeOffset? ShownWrittenAt)
{
    /// <summary>The waiting proposal, else the live one of a row in "Do ponownego sprawdzenia" (approve again).</summary>
    public TranslationProposalSummaryResponse? ProposalToApprove =>
        WaitingProposal ?? (Item.Status is TranslationStatus.NeedsReview ? LiveProposal : null);

    /// <summary>
    /// The item without a place, which only the translation list knows. A text of a catalog entry is the same
    /// item, so anything else a list row shows is set here. The tag is of the text the row shows, so a save
    /// from the list can name it (#1589).
    /// </summary>
    public TranslationListItemResponse ToResponse() =>
        Item with
        {
            ProposalToApprove = ProposalToApprove,
            TranslatedTextETag = TranslatedTextETag.Of(WaitingProposal?.Text ?? Item.TranslatedText)
        };
}

using LotroKoniecDev.TranslationSystem.Contracts.Translations;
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
    DateTimeOffset? ShownWrittenAt)
{
    /// <summary>The waiting proposal, else the live one of a row in "Do ponownego sprawdzenia" (approve again).</summary>
    public TranslationProposalSummaryResponse? ProposalToApprove =>
        WaitingProposal ?? (Item.Status is TranslationStatus.NeedsReview ? LiveProposal : null);

    /// <summary>The tag of the text the row shows, so a save from the list can name it (#1589).</summary>
    public string ShownTextETag => TranslatedTextETag.Of(WaitingProposal?.Text ?? Item.TranslatedText);
}

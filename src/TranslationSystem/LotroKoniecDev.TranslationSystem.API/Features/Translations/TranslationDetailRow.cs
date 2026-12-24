using LotroKoniecDev.TranslationSystem.Contracts.Translations;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// A translation's detail as read, with the state its links and its proposals depend on, so the Contracts
/// DTO stays free of it.
/// </summary>
internal sealed record TranslationDetailRow(
    TranslationDetailResponse Response,
    TranslationProposalResponse? LiveProposal,
    TranslationProposalResponse? WaitingProposal,
    bool IsRemoved)
{
    public TranslationDetailResponse ToResponse() =>
        Response with
        {
            LiveProposal = LiveProposal,
            WaitingProposal = WaitingProposal,
            TranslatedTextETag = TranslatedTextETag.Of(WaitingProposal?.Text ?? Response.TranslatedText)
        };
}

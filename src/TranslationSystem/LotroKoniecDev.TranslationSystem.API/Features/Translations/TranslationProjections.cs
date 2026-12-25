using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The shared views of a translation (ADR-0004), so every slice that returns one builds it the same way.
/// <see cref="ToVisitorListRow"/> is <see cref="ToListRow"/> without any author, its proposals' authors included
/// (#1543): change the pair together. Proposals come from the two pointers (spec 0014). The detail is not here:
/// <see cref="TranslationDetailReader"/> reads it with its memberships.
/// </summary>
internal static class TranslationProjections
{
    public static readonly Expression<Func<TranslationReadModel, TranslationListRow>> ToListRow =
        translation => new TranslationListRow(
            new TranslationListItemResponse(
                translation.Id,
                translation.FileId,
                translation.GossipId,
                translation.SourceText,
                translation.TranslatedText,
                translation.Status,
                translation.SubmittedBy == null
                    ? null
                    : new TranslatorSummaryResponse(translation.SubmittedBy.Id, translation.SubmittedBy.DisplayName),
                translation.UpdatedAt),
            translation.WaitingProposal == null
                ? null
                : new TranslationProposalSummaryResponse(
                    translation.WaitingProposal.Id,
                    translation.WaitingProposal.Text,
                    new TranslatorSummaryResponse(
                        translation.WaitingProposal.Author!.Id, translation.WaitingProposal.Author.DisplayName),
                    translation.WaitingProposal.Outcome),
            translation.LiveProposal == null
                ? null
                : new TranslationProposalSummaryResponse(
                    translation.LiveProposal.Id,
                    translation.LiveProposal.Text,
                    new TranslatorSummaryResponse(translation.LiveProposal.Author!.Id, translation.LiveProposal.Author.DisplayName),
                    translation.LiveProposal.Outcome),
            translation.WaitingProposal != null
                ? (DateTimeOffset?)translation.WaitingProposal.WrittenAt
                : translation.LiveProposal != null
                    ? translation.LiveProposal.WrittenAt
                    : null);

    public static readonly Expression<Func<TranslationReadModel, TranslationListRow>> ToVisitorListRow =
        translation => new TranslationListRow(
            new TranslationListItemResponse(
                translation.Id,
                translation.FileId,
                translation.GossipId,
                translation.SourceText,
                translation.TranslatedText,
                translation.Status,
                null,
                translation.UpdatedAt),
            translation.WaitingProposal == null
                ? null
                : new TranslationProposalSummaryResponse(
                    translation.WaitingProposal.Id, translation.WaitingProposal.Text, null, translation.WaitingProposal.Outcome),
            translation.LiveProposal == null
                ? null
                : new TranslationProposalSummaryResponse(
                    translation.LiveProposal.Id, translation.LiveProposal.Text, null, translation.LiveProposal.Outcome),
            translation.WaitingProposal != null
                ? (DateTimeOffset?)translation.WaitingProposal.WrittenAt
                : translation.LiveProposal != null
                    ? translation.LiveProposal.WrittenAt
                    : null);

    public static readonly Expression<Func<TranslationReadModel, SameSourceTextItemResponse>> ToSameSourceTextItem =
        translation => new SameSourceTextItemResponse(
            translation.Id,
            translation.FileId,
            translation.GossipId,
            translation.TranslatedText,
            translation.Status,
            translation.SubmittedBy == null
                ? null
                : new TranslatorSummaryResponse(translation.SubmittedBy.Id, translation.SubmittedBy.DisplayName));
}

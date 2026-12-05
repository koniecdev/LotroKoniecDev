using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The shared views of a translation (ADR-0004), so every slice that returns one builds it the same way.
/// <see cref="ToVisitorListRow"/> is <see cref="ToListRow"/> without any author, its proposals' authors included
/// (#1543): change the pair together. Proposals come from the two pointers (spec 0014).
/// </summary>
internal static class TranslationProjections
{
    public static readonly Expression<Func<TranslationReadModel, TranslationDetailRow>> ToDetailRow =
        translation => new TranslationDetailRow(
            new TranslationDetailResponse(
                translation.Id,
                translation.FileId,
                translation.GossipId,
                translation.SourceText,
                translation.ArgsOrder,
                translation.ArgsId,
                translation.TranslatedText,
                translation.PreviousSourceText,
                translation.SubmittedBy == null
                    ? null
                    : new TranslatorSummaryResponse(translation.SubmittedBy.Id, translation.SubmittedBy.DisplayName),
                translation.ApprovedBy == null
                    ? null
                    : new TranslatorSummaryResponse(translation.ApprovedBy.Id, translation.ApprovedBy.DisplayName),
                translation.Status,
                translation.CreatedAt,
                translation.UpdatedAt),
            translation.LiveProposal == null
                ? null
                : new TranslationProposalResponse(
                    translation.LiveProposal.Id,
                    translation.LiveProposal.Text,
                    new TranslatorSummaryResponse(translation.LiveProposal.Author!.Id, translation.LiveProposal.Author.DisplayName),
                    translation.LiveProposal.Origin,
                    translation.LiveProposal.CopiedFromProposalId,
                    translation.LiveProposal.Outcome,
                    translation.LiveProposal.CreatedAt,
                    translation.LiveProposal.DecidedBy == null
                        ? null
                        : new TranslatorSummaryResponse(
                            translation.LiveProposal.DecidedBy.Id, translation.LiveProposal.DecidedBy.DisplayName),
                    translation.LiveProposal.DecidedAt),
            translation.WaitingProposal == null
                ? null
                : new TranslationProposalResponse(
                    translation.WaitingProposal.Id,
                    translation.WaitingProposal.Text,
                    new TranslatorSummaryResponse(
                        translation.WaitingProposal.Author!.Id, translation.WaitingProposal.Author.DisplayName),
                    translation.WaitingProposal.Origin,
                    translation.WaitingProposal.CopiedFromProposalId,
                    translation.WaitingProposal.Outcome,
                    translation.WaitingProposal.CreatedAt,
                    null,
                    null),
            translation.RemovedInVersion != null);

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

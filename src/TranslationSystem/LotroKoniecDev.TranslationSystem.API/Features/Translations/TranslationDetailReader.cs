using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.API.Features.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The one way to read a translation's detail. The projection is private, so no slice can answer with a detail
/// whose glossary terms were never looked up: an empty list means that the English holds none (spec 0024).
/// </summary>
internal static class TranslationDetailReader
{
    private static readonly Expression<Func<TranslationReadModel, TranslationDetailRow>> ToDetailRow =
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

    public static async Task<TranslationDetailRow?> ReadAsync(
        IApplicationReadDbContext readDbContext,
        TranslationId id,
        CancellationToken cancellationToken)
    {
        TranslationDetailRow? row = await readDbContext.Translations
            .Where(translation => translation.Id == id)
            .Select(ToDetailRow)
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : row with
            {
                GlossaryTerms = await GlossaryTermFinder.FindInAsync(
                    readDbContext, row.Response.SourceText, cancellationToken)
            };
    }
}

using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Features.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The one way to read a translation's detail. The projection is private, so no slice can answer with a detail
/// whose glossary terms or memberships were never read: an empty list means that the English holds no term
/// (spec 0024), or that no catalog entry names the text or has it, still live, in its own file (spec 0008).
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
            translation.RejectedProposal == null
                ? null
                : new TranslationProposalResponse(
                    translation.RejectedProposal.Id,
                    translation.RejectedProposal.Text,
                    new TranslatorSummaryResponse(
                        translation.RejectedProposal.Author!.Id, translation.RejectedProposal.Author.DisplayName),
                    translation.RejectedProposal.Origin,
                    translation.RejectedProposal.CopiedFromProposalId,
                    translation.RejectedProposal.Outcome,
                    translation.RejectedProposal.CreatedAt,
                    new TranslatorSummaryResponse(
                        translation.RejectedProposal.DecidedBy!.Id, translation.RejectedProposal.DecidedBy.DisplayName),
                    translation.RejectedProposal.DecidedAt)
                {
                    RejectionReason = translation.RejectedProposal.RejectionReason
                },
            translation.RemovedInVersion != null);

    /// <summary>
    /// <c>null</c> when no row has this id. A soft-removed row is returned, with its terms and its memberships.
    /// </summary>
    public static async Task<TranslationDetailRow?> ReadAsync(
        IApplicationReadDbContext readDbContext,
        TranslationId id,
        CancellationToken cancellationToken)
    {
        TranslationDetailRow? row = await readDbContext.Translations
            .Where(translation => translation.Id == id)
            .Select(ToDetailRow)
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            return null;
        }

        int fileId = row.Response.FileId;
        long gossipId = row.Response.GossipId;

        // A second statement, because one would repeat the row's long texts for every membership. A catalog import
        // between the two is harmless: this one looks up by the game's key, never by an entry id (ADR-0086 §3).
        // The sort number of an "other" text decides nothing: an entry never also names that text.
        List<CatalogEntryMembershipResponse> memberships = await readDbContext.CatalogTextSlots
            .Where(slot => slot.FileId == fileId && slot.GossipId == gossipId)
            .Join(
                readDbContext.CatalogEntries,
                slot => slot.EntryId,
                entry => entry.Id,
                (slot, entry) => new { entry.Did, entry.Kind, entry.Name, slot.Role, slot.ObjectiveIndex, slot.SortOrder })
            .Concat(CatalogEntryTexts.OthersIn(readDbContext)
                .Where(other => other.Translation.FileId == fileId && other.Translation.GossipId == gossipId)
                .Select(other => new
                {
                    other.Entry.Did,
                    other.Entry.Kind,
                    other.Entry.Name,
                    Role = CatalogEntryTexts.OtherRole,
                    ObjectiveIndex = (int?)null,
                    SortOrder = 0
                }))
            .OrderBy(membership => membership.Kind)
            .ThenBy(membership => membership.Name)
            .ThenBy(membership => membership.Did)
            .ThenBy(membership => membership.SortOrder)
            .Select(membership => new CatalogEntryMembershipResponse(
                membership.Did,
                membership.Kind,
                membership.Name,
                membership.Role,
                membership.ObjectiveIndex))
            .ToListAsync(cancellationToken);

        return row with
        {
            GlossaryTerms = await GlossaryTermFinder.FindInAsync(
                readDbContext, row.Response.SourceText, cancellationToken),
            Memberships = memberships
        };
    }
}

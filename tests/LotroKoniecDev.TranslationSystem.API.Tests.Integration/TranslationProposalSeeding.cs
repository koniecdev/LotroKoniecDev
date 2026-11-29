using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// Seeds a row's proposals through the domain, as the API writes them (spec 0014). A new row is saved on its
/// own first: the row and its first proposal point at each other, and EF refuses to insert both in one save.
/// Each step saves, so the row ends in step with its stamp.
/// </summary>
internal static class TranslationProposalSeeding
{
    extension(ApplicationWriteDbContext dbContext)
    {
        /// <summary>A save: the row's waiting proposal, replacing the one that waited.</summary>
        public async Task<TranslationProposal> SeedProposalAsync(
            Translation row, string text, TranslatorId author, DateTimeOffset at)
        {
            await dbContext.SaveRowFirstAsync(row);

            TranslationProposal? waiting = row.WaitingProposalId is { } waitingId
                ? await dbContext.TranslationProposals.SingleAsync(proposal => proposal.Id == waitingId)
                : null;
            TranslationProposal proposal = row.Propose(text, author, TranslationProposalOrigin.Save, null, waiting, at).Value;
            dbContext.TranslationProposals.Add(proposal);
            await dbContext.SaveChangesAsync();
            return proposal;
        }

        /// <summary>An approve of the row's waiting proposal from a page that showed the row as it is.</summary>
        public async Task<TranslationProposal> SeedApprovalAsync(Translation row, TranslatorId approver, DateTimeOffset at)
        {
            TranslationProposal waiting = await dbContext.TranslationProposals
                .SingleAsync(proposal => proposal.Id == row.WaitingProposalId);
            TranslationProposal? live = await dbContext.LiveProposalOfAsync(row);

            Result<TranslationApproval> approval = row.Approve(waiting, live, row.UpdatedAt, approver, at);
            if (approval.IsFailure)
            {
                throw new InvalidOperationException($"The seed step could not approve: {approval.Error.Code}.");
            }

            await dbContext.SaveChangesAsync();
            return waiting;
        }

        /// <summary>A save approved at once, so the row has a live text.</summary>
        public async Task<TranslationProposal> SeedApprovedTextAsync(
            Translation row, string text, TranslatorId author, TranslatorId approver, DateTimeOffset at)
        {
            await dbContext.SeedProposalAsync(row, text, author, at);
            return await dbContext.SeedApprovalAsync(row, approver, at);
        }

        /// <summary>An approval again of the live text of a row in "Do ponownego sprawdzenia".</summary>
        public async Task<TranslationProposal> SeedApprovalAgainAsync(Translation row, TranslatorId approver, DateTimeOffset at)
        {
            TranslationProposal live = await dbContext.LiveProposalOfAsync(row)
                ?? throw new InvalidOperationException("The seed step needs a row with a live text.");

            Result<TranslationApproval> approval = row.Approve(live, live, row.UpdatedAt, approver, at);
            TranslationProposal copy = approval.IsSuccess && approval.Value.AddedCopy is { } added
                ? added
                : throw new InvalidOperationException("The seed step could not approve the live text again.");
            dbContext.TranslationProposals.Add(copy);
            await dbContext.SaveChangesAsync();
            return copy;
        }

        /// <summary>Saves a row that is new or that the seed changed after its last step.</summary>
        public async Task SaveRowFirstAsync(Translation row)
        {
            if (dbContext.Entry(row).State is EntityState.Detached)
            {
                dbContext.Translations.Add(row);
            }

            await dbContext.SaveChangesAsync();
        }

        public async Task<TranslationProposal?> LiveProposalOfAsync(Translation row)
            => row.LiveProposalId is { } liveId
                ? await dbContext.TranslationProposals.SingleAsync(proposal => proposal.Id == liveId)
                : null;
    }
}

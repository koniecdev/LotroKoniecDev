using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// Seeds a row's proposals through the domain, as the API writes them (spec 0014). A new row is saved on its
/// own first: the row and its first proposal point at each other, and EF refuses to insert both in one save.
/// Each step saves. EF inserts a new proposal through the row.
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

            TranslationProposal proposal = row.Propose(text, author, TranslationProposalOrigin.Save, null, at).Value;
            await dbContext.SaveChangesAsync();
            return proposal;
        }

        /// <summary>An approve of the row's waiting proposal from a page that showed the row as it is.</summary>
        public async Task<TranslationProposal> SeedApprovalAsync(Translation row, TranslatorId approver, DateTimeOffset at)
        {
            TranslationProposal waiting = row.WaitingProposal
                ?? throw new InvalidOperationException("The seed step needs a row with a waiting proposal.");

            Result<TranslationApproval> approval = row.Approve(waiting.Id, row.UpdatedAt, approver, at);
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

        /// <summary>A send-back of the row's waiting proposal (#1345).</summary>
        public async Task<TranslationProposal> SeedRejectionAsync(
            Translation row, string reason, TranslatorId reviewer, DateTimeOffset at)
        {
            TranslationProposal waiting = row.WaitingProposal
                ?? throw new InvalidOperationException("The seed step needs a row with a waiting proposal.");

            Result<TranslationRejection> rejection = row.Reject(
                waiting.Id, TranslationRejectionReason.Create(reason).Value, reviewer, at);
            if (rejection.IsFailure)
            {
                throw new InvalidOperationException($"The seed step could not send back: {rejection.Error.Code}.");
            }

            await dbContext.SaveChangesAsync();
            return waiting;
        }

        /// <summary>An approval again of the live text of a row in "Do ponownego sprawdzenia".</summary>
        public async Task<TranslationProposal> SeedApprovalAgainAsync(Translation row, TranslatorId approver, DateTimeOffset at)
        {
            TranslationProposal live = row.LiveProposal
                ?? throw new InvalidOperationException("The seed step needs a row with a live text.");

            Result<TranslationApproval> approval = row.Approve(live.Id, row.UpdatedAt, approver, at);
            TranslationProposal copy = approval.IsSuccess && row.LiveProposal is { } added && added != live
                ? added
                : throw new InvalidOperationException("The seed step could not approve the live text again.");
            await dbContext.SaveChangesAsync();
            return copy;
        }

        /// <summary>A restore: an older approved text of the row put back as its live text (#50).</summary>
        public async Task<TranslationProposal> SeedRestoreAsync(
            Translation row, TranslationProposal older, TranslatorId approver, DateTimeOffset at)
        {
            Result<TranslationApproval> approval = row.Approve(older.Id, row.UpdatedAt, approver, at, older);
            TranslationProposal copy = approval.IsSuccess && row.LiveProposal is { Origin: TranslationProposalOrigin.OlderVersionPutBack } added
                ? added
                : throw new InvalidOperationException("The seed step could not put the older text back.");
            await dbContext.SaveChangesAsync();
            return copy;
        }

        /// <summary>
        /// A new row in <paramref name="status"/>. The author wrote each of its texts, and the approver approved it.
        /// </summary>
        /// <param name="waitingCorrection">A newer text that waits on top of the row's state.</param>
        public async Task<Translation> SeedRowInStatusAsync(
            FragmentKey key,
            TranslationStatus status,
            GameVersionId version,
            TranslatorId author,
            TranslatorId approver,
            DateTimeOffset at,
            string? waitingCorrection = null,
            bool removed = false)
        {
            string source = status is TranslationStatus.NothingToTranslate ? "TBD" : $"Text {key.GossipId}";
            Translation row = Translation.Create(key, TranslationSource.Create(source, null, null).Value, version, at).Value;
            await dbContext.SaveRowFirstAsync(row);

            switch (status)
            {
                case TranslationStatus.Draft:
                    await dbContext.SeedProposalAsync(row, "Polski tekst", author, at);
                    break;
                case TranslationStatus.Approved:
                    await dbContext.SeedApprovedTextAsync(row, "Polski tekst", author, approver, at);
                    break;
                case TranslationStatus.NeedsReview:
                    await dbContext.SeedApprovedTextAsync(row, "Polski tekst", author, approver, at);
                    row.ApplySourceChange(TranslationSource.Create($"{source}, reworded", null, null).Value, version, at);
                    break;
            }

            if (waitingCorrection is not null)
            {
                await dbContext.SeedProposalAsync(row, waitingCorrection, author, at);
            }

            if (removed)
            {
                row.MarkRemoved(version, at);
            }

            await dbContext.SaveChangesAsync();
            return row;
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

        /// <summary>
        /// Loads the proposals of a row that the test read without them, in a second statement, so a test can
        /// play a read of the row and its proposals apart.
        /// </summary>
        public async Task LoadProposalsAsync(Translation row)
        {
            await dbContext.Entry(row).Reference(translation => translation.WaitingProposal).LoadAsync();
            await dbContext.Entry(row).Reference(translation => translation.LiveProposal).LoadAsync();
        }
    }
}

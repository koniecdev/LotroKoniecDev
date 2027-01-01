using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;

/// <summary>
/// One version of one row's Polish (spec 0014, ADR-0078). Proposals are only appended: the text never
/// changes, and the outcome is set once. It is an entity inside the <see cref="Translation"/> aggregate,
/// so only the row creates and decides one, and no domain code can delete one.
/// </summary>
public sealed class TranslationProposal : Entity<TranslationProposalId>
{
    public TranslationId TranslationId { get; }
    public TranslationProposalText Text { get; }
    public TranslatorId AuthorId { get; }
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// When the text was written. A copy made by an approval keeps the time of the text it copies, so
    /// an approval never moves a row up in "Tylko moje" (#1491).
    /// </summary>
    public DateTimeOffset WrittenAt { get; }

    public TranslationProposalOrigin Origin { get; }
    public TranslationProposalId? CopiedFromProposalId { get; }
    public TranslationProposalOutcome Outcome { get; private set; }
    public TranslatorId? DecidedById { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>Set exactly on a rejected proposal.</summary>
    public TranslationRejectionReason? RejectionReason { get; private set; }

    public bool IsWaiting => Outcome is TranslationProposalOutcome.Waiting;

    internal void MarkApproved(TranslatorId decidedBy, DateTimeOffset now)
    {
        Ensure.NotEmpty(decidedBy);
        EnsureWaiting();

        Outcome = TranslationProposalOutcome.Approved;
        DecidedById = decidedBy;
        DecidedAt = now;
    }

    internal void MarkRejected(TranslationRejectionReason reason, TranslatorId decidedBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reason);
        Ensure.NotEmpty(decidedBy);
        EnsureWaiting();

        Outcome = TranslationProposalOutcome.Rejected;
        RejectionReason = reason;
        DecidedById = decidedBy;
        DecidedAt = now;
    }

    /// <summary>A newer save took its place, so nobody decided it.</summary>
    internal void MarkReplaced(DateTimeOffset now)
    {
        EnsureWaiting();

        Outcome = TranslationProposalOutcome.Replaced;
        DecidedAt = now;
    }

    internal static TranslationProposal CreateWaiting(
        TranslationId translationId,
        TranslationProposalText text,
        TranslatorId authorId,
        TranslationProposalOrigin origin,
        TranslationProposalId? copiedFromProposalId,
        DateTimeOffset now)
    {
        Ensure.NotEmpty(translationId);
        ArgumentNullException.ThrowIfNull(text);
        Ensure.NotEmpty(authorId);

        return new TranslationProposal(
            TranslationProposalId.Create(),
            translationId,
            text,
            authorId,
            now,
            now,
            origin,
            copiedFromProposalId,
            TranslationProposalOutcome.Waiting,
            decidedById: null,
            decidedAt: null);
    }

    /// <summary>
    /// A copy of an approved text, approved at once (spec 0014: every approval is a row in the
    /// history). Its author is the copied text's author; it is decided by the person who approved it.
    /// </summary>
    internal static TranslationProposal CreateApprovedCopy(
        TranslationProposal copied,
        TranslationProposalOrigin origin,
        TranslatorId decidedBy,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(copied);
        Ensure.NotEmpty(decidedBy);

        return new TranslationProposal(
            TranslationProposalId.Create(),
            copied.TranslationId,
            copied.Text,
            copied.AuthorId,
            now,
            copied.WrittenAt,
            origin,
            copied.Id,
            TranslationProposalOutcome.Approved,
            decidedBy,
            now);
    }

    private TranslationProposal(
        TranslationProposalId id,
        TranslationId translationId,
        TranslationProposalText text,
        TranslatorId authorId,
        DateTimeOffset createdAt,
        DateTimeOffset writtenAt,
        TranslationProposalOrigin origin,
        TranslationProposalId? copiedFromProposalId,
        TranslationProposalOutcome outcome,
        TranslatorId? decidedById,
        DateTimeOffset? decidedAt) : base(id)
    {
        TranslationId = translationId;
        Text = text;
        AuthorId = authorId;
        CreatedAt = createdAt;
        WrittenAt = writtenAt;
        Origin = origin;
        CopiedFromProposalId = copiedFromProposalId;
        Outcome = outcome;
        DecidedById = decidedById;
        DecidedAt = decidedAt;
    }

    private TranslationProposal()
    {
        Text = null!;
    }

    private void EnsureWaiting()
    {
        if (!IsWaiting)
        {
            throw new InvalidOperationException(
                $"Proposal {Id} is {Outcome}; an outcome is set once (spec 0014).");
        }
    }
}

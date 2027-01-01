using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;

/// <summary>
/// One mutable row per <see cref="FragmentKey"/>, with version pointers, so rows are not duplicated on
/// every patch (spec 0001). A saved text is a <see cref="TranslationProposal"/> inside this aggregate; the
/// row holds the live one and the waiting one, and decides what an approve or a reject may take (spec 0014,
/// ADR-0078).
/// </summary>
public sealed class Translation : AggregateRoot<TranslationId>
{
    public FragmentKey FragmentKey { get; }
    public TranslationSource Source { get; private set; }

    /// <summary>
    /// The live text, or the waiting text on a row with nothing live (spec 0014). The previous app
    /// revision reads it, so its meaning never changes.
    /// </summary>
    public string? TranslatedText { get; private set; }

    public string? PreviousSourceText { get; private set; }

    /// <summary>The author of the proposal whose text is in <see cref="TranslatedText"/>.</summary>
    public TranslatorId? SubmittedById { get; private set; }

    public TranslatorId? ApprovedById { get; private set; }
    public TranslationStatus Status { get; private set; }
    public GameVersionId IntroducedInVersion { get; private set; }
    public GameVersionId? LastSourceChangeInVersion { get; private set; }
    public GameVersionId? RemovedInVersion { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public TranslationProposalId? WaitingProposalId { get; private set; }

    /// <summary>Loaded with the row by every load (ADR-0078 §3).</summary>
    public TranslationProposal? WaitingProposal { get; private set; }

    public TranslationProposalId? LiveProposalId { get; private set; }

    /// <summary>Loaded with the row by every load (ADR-0078 §3).</summary>
    public TranslationProposal? LiveProposal { get; private set; }

    /// <summary>
    /// The text that was sent back last, while no newer text waits or went live after it (spec 0014, Q8). Only
    /// the id: no rule of the row reads that text, so no load pays for it (ADR-0078 §2).
    /// </summary>
    public TranslationProposalId? RejectedProposalId { get; private set; }

    public bool IsRemoved => RemovedInVersion is not null;

    /// <summary>The text the edit form shows: the waiting text, else <see cref="TranslatedText"/> (spec 0019).</summary>
    public string? ShownText => WaitingProposal?.Text.Value ?? TranslatedText;

    /// <summary>
    /// The English changed (spec 0001). Draft or approved Polish is parked as
    /// <see cref="TranslationStatus.NeedsReview"/>, and the English it was written for is kept in
    /// <see cref="PreviousSourceText"/> so the translator can compare. A row with no Polish gets its status
    /// from the new English (#1421). It also clears a soft removal: a pair that comes back with a different
    /// source lands here. It adds no proposal (spec 0014).
    /// </summary>
    public void ApplySourceChange(TranslationSource newSource, GameVersionId changedInVersion, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(newSource);
        Ensure.NotEmpty(changedInVersion);

        // From NeedsReview, keep PreviousSourceText, the English of the first invalidation. A save keeps the
        // row in NeedsReview (spec 0014), so a text saved for a later English still shows that first one
        // (owner decision of 2026-11-29, #1384).
        if (Status is TranslationStatus.Draft or TranslationStatus.Approved)
        {
            PreviousSourceText = Source.Text;
            Status = TranslationStatus.NeedsReview;
        }
        else if (Status is TranslationStatus.Untranslated or TranslationStatus.NothingToTranslate)
        {
            Status = StatusWithNoPolish(newSource);

            // A row with nothing to translate takes no text, so nobody could answer the reason any more.
            if (Status is TranslationStatus.NothingToTranslate)
            {
                RejectedProposalId = null;
            }
        }

        Source = newSource;
        LastSourceChangeInVersion = changedInVersion;
        RemovedInVersion = null;
        UpdatedAt = ChangeTime(now);
    }

    /// <summary>
    /// Soft removal (spec 0001): the row leaves translation work and the distributed file but is never
    /// deleted, so <see cref="Restore"/> can undo it when SSG adds the pair back.
    /// </summary>
    public void MarkRemoved(GameVersionId removedInVersion, DateTimeOffset now)
    {
        Ensure.NotEmpty(removedInVersion);

        RemovedInVersion = removedInVersion;
        UpdatedAt = ChangeTime(now);
    }

    /// <summary>
    /// The pair came back with the same source (spec 0001), so the old Polish is still valid and the
    /// status stays, <see cref="TranslationStatus.Approved"/> included.
    /// </summary>
    public void Restore(DateTimeOffset now)
    {
        RemovedInVersion = null;
        UpdatedAt = ChangeTime(now);
    }

    /// <summary>
    /// Gives an old row the status an import gives a new one (#1822). Only a row with no Polish takes it, and a
    /// removed one takes it too, because <see cref="Restore"/> keeps the status. It never takes a status away.
    /// A row whose text was sent back stays as it is, so its author can answer (owner decision of 2026-12-28).
    /// </summary>
    /// <returns>Whether the row changed.</returns>
    public bool ApplyNothingToTranslateRule(DateTimeOffset now)
    {
        if (Status is not TranslationStatus.Untranslated
            || !Source.HasNothingToTranslate
            || RejectedProposalId is not null)
        {
            return false;
        }

        Status = TranslationStatus.NothingToTranslate;
        UpdatedAt = ChangeTime(now);
        return true;
    }

    /// <summary>
    /// The refusals a save and a copy share. A handler calls it before it takes a save permit, which
    /// commits on its own (ADR-0072 §4), so a refused save spends nothing. A soft-removed row is out of
    /// translation work (spec 0001), and so is a row with nothing to translate (#1421). The status decides,
    /// not the English, so a row that already has Polish still takes a save.
    /// </summary>
    public Result CheckCanPropose()
    {
        if (IsRemoved)
        {
            return Result.Failure(DomainErrors.TranslationEntity.CannotEditRemoved);
        }

        return Status is TranslationStatus.NothingToTranslate
            ? Result.Failure(DomainErrors.TranslationEntity.CannotEditNothingToTranslate)
            : Result.Success();
    }

    /// <summary>
    /// The row already shows this text, in the form a save would store it (#1476). A save of it has nothing to
    /// propose, whatever the status (#1589).
    /// </summary>
    public bool Shows(string typedText) =>
        string.Equals(ShownText, Source.RemoveTrailingLineBreaksFrom(typedText), StringComparison.Ordinal);

    /// <summary>
    /// Adds a waiting proposal and replaces the one that waited (spec 0014, Q2). A save never changes the
    /// live text or takes the row out of the game file: <see cref="TranslationStatus.NeedsReview"/> stays,
    /// a row with a live text stays <see cref="TranslationStatus.Approved"/>, any other row becomes
    /// <see cref="TranslationStatus.Draft"/>. The guards are programmer-error checks on the text as sent:
    /// the translator gets the message from the handler's validator and its placeholder check (#1437).
    /// The caller takes the <see cref="UnsupportedCharacters"/> out first, because that can change both
    /// checks. The stored text loses the trailing line breaks of #1476.
    /// </summary>
    public Result<TranslationProposal> Propose(
        string typedText,
        TranslatorId author,
        TranslationProposalOrigin origin,
        TranslationProposalId? copiedFromProposalId,
        DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typedText);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            typedText.Length, DatFormatConstants.MaxTranslatedTextLength, nameof(typedText));
        Ensure.NotEmpty(author);

        if (origin is not (TranslationProposalOrigin.Save or TranslationProposalOrigin.IdenticalTextCopy))
        {
            throw new ArgumentOutOfRangeException(nameof(origin), origin, "Only a save and a copy of an identical text propose here.");
        }

        bool isCopy = origin is TranslationProposalOrigin.IdenticalTextCopy;
        if (isCopy != copiedFromProposalId.HasValue)
        {
            throw new ArgumentException("A copy names the proposal it copies, and a save names none.", nameof(copiedFromProposalId));
        }

        Result placeholderCheck = Source.CheckPlaceholderCountOf(typedText);
        if (placeholderCheck.IsFailure)
        {
            throw new ArgumentException(placeholderCheck.Error.Message, nameof(typedText));
        }

        Result canPropose = CheckCanPropose();
        if (canPropose.IsFailure)
        {
            return Result.Failure<TranslationProposal>(canPropose.Error);
        }

        TranslationProposal? waiting = WaitingProposal;
        if (waiting is { IsWaiting: false })
        {
            return Result.Failure<TranslationProposal>(DomainErrors.TranslationEntity.ChangedMeanwhile);
        }

        Result<TranslationProposalText> textResult = TranslationProposalText.Create(Source.RemoveTrailingLineBreaksFrom(typedText));
        if (textResult.IsFailure)
        {
            throw new ArgumentException(textResult.Error.Message, nameof(typedText));
        }

        DateTimeOffset changedAt = ChangeTime(now);
        waiting?.MarkReplaced(changedAt);

        TranslationProposal proposal = TranslationProposal.CreateWaiting(
            Id, textResult.Value, author, origin, copiedFromProposalId, changedAt);
        SetWaiting(proposal);
        RejectedProposalId = null;

        if (LiveProposalId is null)
        {
            TranslatedText = proposal.Text.Value;
            SubmittedById = author;
        }

        if (Status is not TranslationStatus.NeedsReview)
        {
            Status = LiveProposalId is null ? TranslationStatus.Draft : TranslationStatus.Approved;
        }

        UpdatedAt = changedAt;

        return Result.Success(proposal);
    }

    /// <summary>
    /// Approves the proposal the caller saw (spec 0014): the waiting one, the live one of a
    /// <see cref="TranslationStatus.NeedsReview"/> row (an approval again), or an older approved one (a restore).
    /// The last two go live as a new copy, and a waiting proposal stays waiting. Any other proposal, or a row that
    /// changed since <paramref name="seenUpdatedAt"/>, is a conflict, except a repeat of the caller's own approve
    /// that already took effect after it ("Retries"). A text whose marker count does not fit the current English
    /// is refused, because the patcher would skip it (#1524).
    /// </summary>
    /// <param name="olderProposal">
    /// The named proposal when the row holds it neither as waiting nor as live. A load brings only those two,
    /// so the caller reads it for a restore (ADR-0078 §2).
    /// </param>
    public Result<TranslationApproval> Approve(
        TranslationProposalId proposalId,
        DateTimeOffset seenUpdatedAt,
        TranslatorId approvedBy,
        DateTimeOffset now,
        TranslationProposal? olderProposal = null)
    {
        Ensure.NotEmpty(approvedBy);

        if (IsRemoved)
        {
            return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.CannotApproveRemoved);
        }

        if (UpdatedAt != seenUpdatedAt)
        {
            return IsRepeatOfOwnApproval(proposalId, seenUpdatedAt, approvedBy)
                ? Result.Success(TranslationApproval.Repeat)
                : Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.StaleProposal);
        }

        if (WaitingProposalId is null && LiveProposalId is null)
        {
            return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.CannotApproveWithoutTranslation);
        }

        if ((FindApprovableProposal(proposalId) ?? FindRestorableProposal(proposalId, olderProposal)) is not { } proposal)
        {
            return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.StaleProposal);
        }

        bool isWaitingProposal = proposal.Id == WaitingProposalId;

        // A defensive check: the row and its proposals are read in one statement (ADR-0078).
        if (isWaitingProposal && !proposal.IsWaiting)
        {
            return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.ChangedMeanwhile);
        }

        // One check for every text that becomes live, so it stays before the branches below.
        Result placeholderCheck = Source.CheckPlaceholderCountOf(proposal.Text.Value);
        if (placeholderCheck.IsFailure)
        {
            return Result.Failure<TranslationApproval>(placeholderCheck.Error);
        }

        DateTimeOffset changedAt = ChangeTime(now);

        if (isWaitingProposal)
        {
            proposal.MarkApproved(approvedBy, changedAt);
            SetWaiting(null);
            PublishLive(proposal, approvedBy, changedAt);
        }
        else
        {
            TranslationProposalOrigin origin = proposal.Id == LiveProposalId
                ? TranslationProposalOrigin.ApprovedAgain
                : TranslationProposalOrigin.OlderVersionPutBack;
            TranslationProposal copy = TranslationProposal.CreateApprovedCopy(proposal, origin, approvedBy, changedAt);
            PublishLive(copy, approvedBy, changedAt);
        }

        return Result.Success(new TranslationApproval(false));
    }

    /// <summary>
    /// Sends the waiting proposal back with a reason (spec 0014). A live text and the row's status stay. A row
    /// with nothing live loses its last Polish and becomes <see cref="TranslationStatus.Untranslated"/>, whatever
    /// its English (owner decision of 2026-12-28). Any other proposal is a conflict, except a repeat of the
    /// caller's own reject ("Retries"). Nobody sends back their own text.
    /// </summary>
    /// <param name="decidedProposal">
    /// The named proposal when it is not the waiting one. No load of the row brings it, so the caller reads it
    /// for the repeat rule (ADR-0078 §2).
    /// </param>
    public Result<TranslationRejection> Reject(
        TranslationProposalId proposalId,
        TranslationRejectionReason reason,
        TranslatorId rejectedBy,
        DateTimeOffset now,
        TranslationProposal? decidedProposal = null)
    {
        ArgumentNullException.ThrowIfNull(reason);
        Ensure.NotEmpty(rejectedBy);

        if (IsRemoved)
        {
            return Result.Failure<TranslationRejection>(DomainErrors.TranslationEntity.CannotRejectRemoved);
        }

        if (WaitingProposal is not { } waiting || waiting.Id != proposalId)
        {
            return IsRepeatOfOwnRejection(proposalId, rejectedBy, decidedProposal)
                ? Result.Success(TranslationRejection.Repeat)
                : Result.Failure<TranslationRejection>(DomainErrors.TranslationEntity.StaleProposal);
        }

        // A defensive check, as in Approve.
        if (!waiting.IsWaiting)
        {
            return Result.Failure<TranslationRejection>(DomainErrors.TranslationEntity.ChangedMeanwhile);
        }

        if (waiting.AuthorId == rejectedBy)
        {
            return Result.Failure<TranslationRejection>(DomainErrors.TranslationProposalEntity.OwnProposal);
        }

        DateTimeOffset changedAt = ChangeTime(now);
        waiting.MarkRejected(reason, rejectedBy, changedAt);
        SetWaiting(null);
        RejectedProposalId = waiting.Id;

        if (LiveProposalId is null)
        {
            TranslatedText = null;
            SubmittedById = null;
            PreviousSourceText = null;
            Status = TranslationStatus.Untranslated;
        }

        UpdatedAt = changedAt;

        return Result.Success(new TranslationRejection(false));
    }

    public static Result<Translation> Create(
        FragmentKey fragmentKey,
        TranslationSource source,
        GameVersionId introducedInVersion,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(fragmentKey);
        ArgumentNullException.ThrowIfNull(source);
        Ensure.NotEmpty(introducedInVersion);
        Ensure.NotEmpty(now);

        Translation instance = new(TranslationId.Create(), fragmentKey, source, introducedInVersion, now);

        return Result.Success(instance);
    }

    private Translation(
        TranslationId id,
        FragmentKey fragmentKey,
        TranslationSource source,
        GameVersionId introducedInVersion,
        DateTimeOffset now) : base(id)
    {
        FragmentKey = fragmentKey;
        Source = source;
        IntroducedInVersion = introducedInVersion;
        Status = StatusWithNoPolish(source);
        CreatedAt = now;
        UpdatedAt = now;
    }

    private Translation()
    {
        FragmentKey = null!;
        Source = null!;
    }

    private static TranslationStatus StatusWithNoPolish(TranslationSource source) =>
        source.HasNothingToTranslate ? TranslationStatus.NothingToTranslate : TranslationStatus.Untranslated;

    /// <summary>
    /// The caller's approve already took effect after the page was loaded: the named proposal is live and
    /// the caller decided it, or the live one is the caller's copy of it (an approval again or a restore, never
    /// a copy of an identical text, which names a proposal of another row). Strictly after,
    /// because an approval writes one time into its decided-at and <see cref="UpdatedAt"/>, so a page
    /// loaded right after it shows that same time (<see cref="ChangeTime"/>).
    /// </summary>
    private bool IsRepeatOfOwnApproval(
        TranslationProposalId proposalId,
        DateTimeOffset seenUpdatedAt,
        TranslatorId approvedBy)
    {
        if (LiveProposal is not { } live)
        {
            return false;
        }

        bool namedIsLive = proposalId == live.Id;
        bool liveCopiesNamed = live.Origin is TranslationProposalOrigin.ApprovedAgain or TranslationProposalOrigin.OlderVersionPutBack
            && live.CopiedFromProposalId == proposalId;

        return (namedIsLive || liveCopiesNamed)
            && live.DecidedById == approvedBy
            && live.DecidedAt > seenUpdatedAt;
    }

    private bool IsRepeatOfOwnRejection(
        TranslationProposalId proposalId,
        TranslatorId rejectedBy,
        TranslationProposal? decidedProposal) =>
        decidedProposal is { Outcome: TranslationProposalOutcome.Rejected } decided
        && decided.Id == proposalId
        && decided.TranslationId == Id
        && decided.DecidedById == rejectedBy;

    /// <summary>
    /// The proposal an approve may take: the waiting one, or the live one of a
    /// <see cref="TranslationStatus.NeedsReview"/> row.
    /// </summary>
    private TranslationProposal? FindApprovableProposal(TranslationProposalId proposalId)
    {
        if (WaitingProposal is { } waiting && waiting.Id == proposalId)
        {
            return waiting;
        }

        return Status is TranslationStatus.NeedsReview && LiveProposal is { } live && live.Id == proposalId
            ? live
            : null;
    }

    /// <summary>The older approved proposal of this row that a restore puts back (#50).</summary>
    private TranslationProposal? FindRestorableProposal(
        TranslationProposalId proposalId,
        TranslationProposal? olderProposal)
    {
        return olderProposal is { Outcome: TranslationProposalOutcome.Approved } older
               && older.Id == proposalId
               && older.Id != LiveProposalId
               && older.TranslationId == Id
            ? older
            : null;
    }

    private void PublishLive(TranslationProposal proposal, TranslatorId approvedBy, DateTimeOffset changedAt)
    {
        LiveProposalId = proposal.Id;
        LiveProposal = proposal;
        TranslatedText = proposal.Text.Value;
        SubmittedById = proposal.AuthorId;
        ApprovedById = approvedBy;
        Status = TranslationStatus.Approved;
        PreviousSourceText = null;
        RejectedProposalId = null;
        UpdatedAt = changedAt;
    }

    private void SetWaiting(TranslationProposal? proposal)
    {
        WaitingProposalId = proposal?.Id;
        WaitingProposal = proposal;
    }

    /// <summary>
    /// The one time a write stamps on the row and on every proposal it adds, replaces or decides. It never
    /// goes back behind <see cref="UpdatedAt"/>: the import takes its time before its long transaction, and
    /// the repeat rule needs every decision to carry the row's new last change (spec 0014, "Retries").
    /// </summary>
    private DateTimeOffset ChangeTime(DateTimeOffset now) =>
        now < UpdatedAt ? UpdatedAt.AddTicks(TimeSpan.TicksPerMicrosecond) : now;
}

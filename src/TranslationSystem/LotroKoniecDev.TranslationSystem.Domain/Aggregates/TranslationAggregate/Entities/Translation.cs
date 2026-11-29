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
/// every patch (spec 0001). Every save is a <see cref="TranslationProposal"/> inside this aggregate; the
/// row holds the live one and the waiting one, and decides what an approve may take (spec 0014, ADR-0078).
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

    /// <summary>
    /// Loaded with the row by every repository load except the import's (ADR-0078), so it is
    /// <c>null</c> on such a row even when <see cref="WaitingProposalId"/> is set.
    /// </summary>
    public TranslationProposal? WaitingProposal { get; private set; }

    public TranslationProposalId? LiveProposalId { get; private set; }

    /// <summary>Loaded the same way as <see cref="WaitingProposal"/>.</summary>
    public TranslationProposal? LiveProposal { get; private set; }

    /// <summary>
    /// The <see cref="UpdatedAt"/> this revision last wrote on a row with a proposal (spec 0014, "The
    /// deploy window"). #1497 removes it.
    /// </summary>
    public DateTimeOffset? ProposalStampAt { get; private set; }

    /// <summary>Whether the row was <see cref="TranslationStatus.NeedsReview"/> after that write; #1388 reads it.</summary>
    public bool? ProposalStampNeedsReview { get; private set; }

    public bool IsRemoved => RemovedInVersion is not null;

    public bool IsOutOfStep => ProposalStamp.IsOutOfStep(ProposalStampAt, UpdatedAt, TranslatedText is not null);

    /// <summary>The text the edit form shows: the waiting text, else <see cref="TranslatedText"/> (spec 0019).</summary>
    public string? ShownText
    {
        get
        {
            EnsureWaitingProposalLoaded();
            return WaitingProposal?.Text.Value ?? TranslatedText;
        }
    }

    /// <summary>
    /// The English changed (spec 0001). Draft or approved Polish is parked as
    /// <see cref="TranslationStatus.NeedsReview"/>, and the English it was written for is kept in
    /// <see cref="PreviousSourceText"/> so the translator can compare. It also clears a soft removal: a
    /// pair that comes back with a different source lands here. It adds no proposal (spec 0014), and it
    /// writes a row out of step too, because the import never stops.
    /// </summary>
    public void ApplySourceChange(TranslationSource newSource, GameVersionId changedInVersion, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(newSource);
        Ensure.NotEmpty(changedInVersion);

        bool wasInStep = !IsOutOfStep;

        // From NeedsReview, keep PreviousSourceText, the English of the first invalidation. A save keeps the
        // row in NeedsReview (spec 0014), so a text saved for a later English still shows that first one
        // (owner decision of 2026-11-29, #1384).
        if (Status is TranslationStatus.Draft or TranslationStatus.Approved)
        {
            PreviousSourceText = Source.Text;
            Status = TranslationStatus.NeedsReview;
        }

        Source = newSource;
        LastSourceChangeInVersion = changedInVersion;
        RemovedInVersion = null;
        Touch(ChangeTime(now), wasInStep, writesProposal: false);
    }

    /// <summary>
    /// Soft removal (spec 0001): the row leaves translation work and the distributed file but is never
    /// deleted, so <see cref="Restore"/> can undo it when SSG adds the pair back.
    /// </summary>
    public void MarkRemoved(GameVersionId removedInVersion, DateTimeOffset now)
    {
        Ensure.NotEmpty(removedInVersion);

        bool wasInStep = !IsOutOfStep;

        RemovedInVersion = removedInVersion;
        Touch(ChangeTime(now), wasInStep, writesProposal: false);
    }

    /// <summary>
    /// The pair came back with the same source (spec 0001), so the old Polish is still valid and the
    /// status stays, <see cref="TranslationStatus.Approved"/> included.
    /// </summary>
    public void Restore(DateTimeOffset now)
    {
        bool wasInStep = !IsOutOfStep;

        RemovedInVersion = null;
        Touch(ChangeTime(now), wasInStep, writesProposal: false);
    }

    /// <summary>
    /// The refusals a save and a copy share. A handler calls it before it takes a save permit, which
    /// commits on its own (ADR-0072 §4), so a refused save spends nothing.
    /// </summary>
    public Result CheckCanPropose()
    {
        // A soft-removed row is out of translation work (spec 0001).
        if (IsRemoved)
        {
            return Result.Failure(DomainErrors.TranslationEntity.CannotEditRemoved);
        }

        return IsOutOfStep
            ? Result.Failure(DomainErrors.TranslationEntity.OutOfStep)
            : Result.Success();
    }

    /// <summary>
    /// Adds a waiting proposal and replaces the one that waited (spec 0014, Q2). A save never changes the
    /// live text or takes the row out of the game file: <see cref="TranslationStatus.NeedsReview"/> stays,
    /// a row with a live text stays <see cref="TranslationStatus.Approved"/>, any other row becomes
    /// <see cref="TranslationStatus.Draft"/>. The guards are programmer-error checks on the text as sent:
    /// the translator gets the message from the handler's validator and its placeholder check (#1437).
    /// The stored text loses the trailing line breaks of #1476.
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

        EnsureWaitingProposalLoaded();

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

        if (LiveProposalId is null)
        {
            TranslatedText = proposal.Text.Value;
            SubmittedById = author;
        }

        if (Status is not TranslationStatus.NeedsReview)
        {
            Status = LiveProposalId is null ? TranslationStatus.Draft : TranslationStatus.Approved;
        }

        Touch(changedAt, wasInStep: true, writesProposal: true);

        return Result.Success(proposal);
    }

    /// <summary>
    /// Approves the proposal the caller saw (spec 0014). The waiting proposal becomes the live text; the
    /// live one of a <see cref="TranslationStatus.NeedsReview"/> row is approved again as a new copy, and a
    /// waiting proposal stays waiting. Either way <see cref="PreviousSourceText"/> is cleared. A row that
    /// changed since <paramref name="seenUpdatedAt"/> is a conflict, except a repeat of the caller's own
    /// approve that already took effect after it (spec 0014, "Retries"). Only the waiting and the live
    /// proposal can be approved here; any other id is a stale page.
    /// </summary>
    public Result<TranslationApproval> Approve(
        TranslationProposalId proposalId,
        DateTimeOffset seenUpdatedAt,
        TranslatorId approvedBy,
        DateTimeOffset now)
    {
        Ensure.NotEmpty(approvedBy);
        EnsureWaitingProposalLoaded();
        EnsureLiveProposalLoaded();

        if (IsRemoved)
        {
            return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.CannotApproveRemoved);
        }

        if (IsOutOfStep)
        {
            return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.OutOfStep);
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

        DateTimeOffset changedAt = ChangeTime(now);

        if (WaitingProposal is { } waiting && waiting.Id == proposalId)
        {
            // A defensive check: the row and its proposals are read in one statement (ADR-0078).
            if (!waiting.IsWaiting)
            {
                return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.ChangedMeanwhile);
            }

            waiting.MarkApproved(approvedBy, changedAt);
            SetWaiting(null);
            PublishLive(waiting, approvedBy, changedAt);

            return Result.Success(new TranslationApproval(false));
        }

        if (LiveProposal is { } live && live.Id == proposalId && Status is TranslationStatus.NeedsReview)
        {
            TranslationProposal copy = TranslationProposal.CreateApprovedCopy(
                live, TranslationProposalOrigin.ApprovedAgain, approvedBy, changedAt);
            PublishLive(copy, approvedBy, changedAt);

            return Result.Success(new TranslationApproval(false));
        }

        // An older approved proposal is a restore, which comes with #50.
        return Result.Failure<TranslationApproval>(DomainErrors.TranslationEntity.StaleProposal);
    }

    public static Result<Translation> CreateUntranslated(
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
        Status = TranslationStatus.Untranslated;
        CreatedAt = now;
        UpdatedAt = now;
    }

    private Translation()
    {
        FragmentKey = null!;
        Source = null!;
    }

    /// <summary>
    /// The caller's approve already took effect after the page was loaded: the named proposal is live and
    /// the caller decided it, or the live proposal is the caller's approved-again copy of it. The named
    /// proposal of such a copy is no longer waiting or live, so only its id is compared. Strictly after,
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
        bool liveCopiesNamed = live.Origin is TranslationProposalOrigin.ApprovedAgain
            && live.CopiedFromProposalId == proposalId;

        return (namedIsLive || liveCopiesNamed)
            && live.DecidedById == approvedBy
            && live.DecidedAt > seenUpdatedAt;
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
        Touch(changedAt, wasInStep: true, writesProposal: true);
    }

    private void SetWaiting(TranslationProposal? proposal)
    {
        WaitingProposalId = proposal?.Id;
        WaitingProposal = proposal;
    }

    /// <summary>
    /// A row from the import's load has its proposal ids but not the proposals (ADR-0078). A method that
    /// reads a proposal would then see none and write a wrong state, so it stops here.
    /// </summary>
    private void EnsureWaitingProposalLoaded()
    {
        if (WaitingProposalId is not null && WaitingProposal is null)
        {
            throw new InvalidOperationException(
                $"Translation {Id} was loaded without its waiting proposal; load the whole aggregate (ADR-0078).");
        }
    }

    private void EnsureLiveProposalLoaded()
    {
        if (LiveProposalId is not null && LiveProposal is null)
        {
            throw new InvalidOperationException(
                $"Translation {Id} was loaded without its live proposal; load the whole aggregate (ADR-0078).");
        }
    }

    /// <summary>
    /// The one time a write stamps on the row and on every proposal it adds, replaces or decides. It never
    /// goes back behind <see cref="UpdatedAt"/>: the import takes its time before its long transaction, and
    /// the repeat rule needs every decision to carry the row's new last change (spec 0014, "Retries").
    /// </summary>
    private DateTimeOffset ChangeTime(DateTimeOffset now) =>
        now < UpdatedAt ? UpdatedAt.AddTicks(TimeSpan.TicksPerMicrosecond) : now;

    /// <summary>
    /// The only setter of <see cref="UpdatedAt"/>, so the stamp follows every write of this revision
    /// (spec 0014, "The deploy window"). A row out of step keeps its stamp until #1388, and a row with no
    /// stamp gets one only from the write that gives it a proposal.
    /// </summary>
    private void Touch(DateTimeOffset changedAt, bool wasInStep, bool writesProposal)
    {
        UpdatedAt = changedAt;

        if (wasInStep && (ProposalStampAt is not null || writesProposal))
        {
            ProposalStampAt = changedAt;
            ProposalStampNeedsReview = Status is TranslationStatus.NeedsReview;
        }
    }
}

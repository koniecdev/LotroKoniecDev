using System.Reflection;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.TranslationAggregate;

/// <summary>
/// Every test that writes one row twice moves the clock: a fixed clock would give two writes the same
/// <c>UpdatedAt</c> and hide the stale-page and deploy-window cases (spec 0014).
/// </summary>
public sealed class TranslationTests
{
    private static readonly DateTimeOffset Created = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Saved = new(2026, 6, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Approved = new(2026, 6, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Changed = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 6, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly GameVersionId IntroducedVersion = GameVersionId.Create();
    private static readonly GameVersionId ChangeVersion = GameVersionId.Create();
    private static readonly TranslatorId Submitter = TranslatorId.Create();
    private static readonly TranslatorId OtherTranslator = TranslatorId.Create();
    private static readonly TranslatorId Approver = TranslatorId.Create();
    private static readonly TranslatorId OtherApprover = TranslatorId.Create();

    [Fact]
    public void CreateUntranslated_WithValidInputs_ShouldStartUntranslated()
    {
        // Act
        Result<Translation> result = Translation.CreateUntranslated(Key(), Source("Hello"), IntroducedVersion, Created);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        Translation translation = result.Value;
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
        translation.TranslatedText.ShouldBeNull();
        translation.IntroducedInVersion.ShouldBe(IntroducedVersion);
        translation.IsRemoved.ShouldBeFalse();
        translation.CreatedAt.ShouldBe(Created);
        translation.UpdatedAt.ShouldBe(Created);
        translation.WaitingProposalId.ShouldBeNull();
        translation.LiveProposalId.ShouldBeNull();
        translation.ProposalStampAt.ShouldBeNull();
        translation.IsOutOfStep.ShouldBeFalse();
    }

    [Fact]
    public void ApplySourceChange_WhenUntranslated_ShouldUpdateSourceWithoutInvalidating()
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Assert
        translation.Source.Text.ShouldBe("New English");
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
        translation.PreviousSourceText.ShouldBeNull();
        translation.LastSourceChangeInVersion.ShouldBe(ChangeVersion);
        translation.UpdatedAt.ShouldBe(Changed);
        translation.ProposalStampAt.ShouldBeNull();
    }

    [Fact]
    public void ApplySourceChange_WhenAProposalWaits_ShouldInvalidateKeepThePolishAndAddNoProposal()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Stary polski", Submitter, Saved);

        // Act
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.PreviousSourceText.ShouldBe("Old English");
        translation.Source.Text.ShouldBe("New English");
        translation.TranslatedText.ShouldBe("Stary polski");
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        translation.LastSourceChangeInVersion.ShouldBe(ChangeVersion);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void ApplySourceChange_OnAnApprovedRow_ShouldInvalidateAndMoveTheStampWithTheFlag()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);

        // Act
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.LiveProposalId.ShouldBe(live.Id);
        translation.ProposalStampAt.ShouldBe(Changed);
        translation.ProposalStampNeedsReview.ShouldBe(true);
        translation.IsOutOfStep.ShouldBeFalse();
    }

    [Fact]
    public void ApplySourceChange_OnAlreadyNeedsReviewRow_ShouldKeepFirstSupersededSource()
    {
        // Arrange: reworded twice before review (spec 0001). The old English must stay the one the
        // Polish was written for, not an intermediate source nobody translated.
        Translation translation = CreateUntranslated();
        Propose(translation, "Stary polski", Submitter, Saved);
        translation.ApplySourceChange(Source("Reworded once"), ChangeVersion, Changed);

        // Act
        translation.ApplySourceChange(Source("Reworded twice"), ChangeVersion, Later);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.PreviousSourceText.ShouldBe("Old English");
        translation.Source.Text.ShouldBe("Reworded twice");
        translation.TranslatedText.ShouldBe("Stary polski");
    }

    [Fact]
    public void ApplySourceChange_AfterASaveOnANeedsReviewRow_ShouldKeepFirstSupersededSource()
    {
        // Arrange: a save no longer clears "Do ponownego sprawdzenia" (spec 0014), so the English of the first
        // invalidation stays, as the owner decided on 2026-11-29 (#1384, wiki Mechanizm-diff).
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Stary polski", Submitter, Saved);
        translation.ApplySourceChange(Source("Reworded once"), ChangeVersion, Approved);
        Propose(translation, "Nowy polski", Submitter, Changed);

        // Act
        translation.ApplySourceChange(Source("Reworded twice"), ChangeVersion, Later);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.PreviousSourceText.ShouldBe("Old English");
        translation.TranslatedText.ShouldBe("Nowy polski");
    }

    [Fact]
    public void ApplySourceChange_AfterTheReworkedTextWasApproved_ShouldRefreshPreviousSource()
    {
        // Arrange: the approval clears the old English, so the next change compares with the English the
        // approved text was written for (spec 0001).
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Stary polski", Submitter, Saved);
        translation.ApplySourceChange(Source("Reworded once"), ChangeVersion, Approved);
        TranslationProposal reworked = Propose(translation, "Nowy polski", Submitter, Changed);
        translation.Approve(reworked.Id, Changed, Approver, Later).IsSuccess.ShouldBeTrue();

        // Act
        translation.ApplySourceChange(Source("Reworded twice"), ChangeVersion, Later.AddDays(1));

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.PreviousSourceText.ShouldBe("Reworded once");
        translation.TranslatedText.ShouldBe("Nowy polski");
    }

    [Fact]
    public void MarkRemoved_ShouldSoftMarkWithVersion()
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        translation.MarkRemoved(ChangeVersion, Changed);

        // Assert
        translation.IsRemoved.ShouldBeTrue();
        translation.RemovedInVersion.ShouldBe(ChangeVersion);
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Fact]
    public void Restore_ShouldClearRemovalAndKeepStatusAndProposals()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Polski", Submitter, Saved);
        translation.MarkRemoved(ChangeVersion, Changed);

        // Act
        translation.Restore(Later);

        // Assert
        translation.IsRemoved.ShouldBeFalse();
        translation.RemovedInVersion.ShouldBeNull();
        translation.Status.ShouldBe(TranslationStatus.Draft);
        translation.TranslatedText.ShouldBe("Polski");
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        translation.ProposalStampAt.ShouldBe(Later);
    }

    [Fact]
    public void ApplySourceChange_WhenRemoved_ShouldClearRemoval()
    {
        // Arrange: a re-added pair whose source differs lands here (spec 0001).
        Translation translation = CreateUntranslated();
        translation.MarkRemoved(ChangeVersion, Changed);

        // Act
        translation.ApplySourceChange(Source("Reworded"), ChangeVersion, Later);

        // Assert
        translation.IsRemoved.ShouldBeFalse();
        translation.Source.Text.ShouldBe("Reworded");
    }

    [Fact]
    public void Propose_OnAnUntranslatedRow_ShouldAddAWaitingProposalAndMakeTheRowADraft()
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "Witaj", Submitter, TranslationProposalOrigin.Save, null, Saved);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        TranslationProposal proposal = result.Value;
        proposal.TranslationId.ShouldBe(translation.Id);
        proposal.Text.Value.ShouldBe("Witaj");
        proposal.AuthorId.ShouldBe(Submitter);
        proposal.Origin.ShouldBe(TranslationProposalOrigin.Save);
        proposal.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        proposal.CreatedAt.ShouldBe(Saved);
        proposal.WrittenAt.ShouldBe(Saved);
        proposal.CopiedFromProposalId.ShouldBeNull();
        proposal.DecidedById.ShouldBeNull();
        proposal.DecidedAt.ShouldBeNull();
        translation.WaitingProposalId.ShouldBe(proposal.Id);
        translation.LiveProposalId.ShouldBeNull();
        translation.TranslatedText.ShouldBe("Witaj");
        translation.SubmittedById.ShouldBe(Submitter);
        translation.Status.ShouldBe(TranslationStatus.Draft);
        translation.UpdatedAt.ShouldBe(Saved);
    }

    [Fact]
    public void Propose_FirstProposalOfARow_ShouldStampTheRow()
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        Propose(translation, "Witaj", Submitter, Saved);

        // Assert
        translation.ProposalStampAt.ShouldBe(Saved);
        translation.ProposalStampNeedsReview.ShouldBe(false);
        translation.IsOutOfStep.ShouldBeFalse();
    }

    [Fact]
    public void Propose_TextAtTheDatLimit_ShouldAddTheProposal()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        string atLimit = new('ą', DatFormatConstants.MaxTranslatedTextLength);

        // Act
        TranslationProposal proposal = Propose(translation, atLimit, Submitter, Saved);

        // Assert
        proposal.Text.Value.ShouldBe(atLimit);
        translation.TranslatedText.ShouldBe(atLimit);
    }

    [Fact]
    public void Propose_TextLongerThanTheDatAllows_ShouldThrowAndLeaveTheRowUntouched()
    {
        // Arrange: the validator and the CHECK refuse this first (ADR-0043); the guard is the last resort.
        Translation translation = CreateUntranslated();
        string tooLong = new('ą', DatFormatConstants.MaxTranslatedTextLength + 1);

        // Act
        Action propose = () => translation.Propose(tooLong, Submitter, TranslationProposalOrigin.Save, null, Saved);

        // Assert
        propose.ShouldThrow<ArgumentOutOfRangeException>();
        translation.TranslatedText.ShouldBeNull();
        translation.WaitingProposalId.ShouldBeNull();
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
    }

    [Fact]
    public void Propose_TextEndingWithEnter_ShouldStoreItWithoutTheLineBreak()
    {
        // Arrange: the English ends with no line break (#1476).
        Translation translation = CreateUntranslated();

        // Act
        TranslationProposal proposal = Propose(translation, "Pokaż wszystko\r\n", Submitter, Saved);

        // Assert
        proposal.Text.Value.ShouldBe("Pokaż wszystko");
        translation.TranslatedText.ShouldBe("Pokaż wszystko");
    }

    [Fact]
    public void Propose_WhenTheEnglishEndsWithALineBreak_ShouldKeepThePolishLineBreak()
    {
        // Arrange
        Translation translation = Translation.CreateUntranslated(
            Key(), Source("First line\r\n"), IntroducedVersion, Created).Value;

        // Act
        TranslationProposal proposal = Propose(translation, "Linia pierwsza\r\n", Submitter, Saved);

        // Assert
        proposal.Text.Value.ShouldBe("Linia pierwsza\r\n");
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n\r\n")]
    public void Propose_TextOfOnlyLineBreaks_ShouldThrowAndLeaveTheRowUntouched(string lineBreaks)
    {
        // Arrange: the blank check counts the text as sent, as the validator does (#1476).
        Translation translation = CreateUntranslated();

        // Act
        Action propose = () => translation.Propose(lineBreaks, Submitter, TranslationProposalOrigin.Save, null, Saved);

        // Assert
        propose.ShouldThrow<ArgumentException>();
        translation.WaitingProposalId.ShouldBeNull();
    }

    [Theory]
    [InlineData("Witaj")]
    [InlineData("<--DO_NOT_TOUCH!--> i <--DO_NOT_TOUCH!-->")]
    public void Propose_WithADifferentPlaceholderCountThanTheEnglish_ShouldThrowAndLeaveTheRowUntouched(string polish)
    {
        // Arrange: the handler refuses this with a 400 first (#1437); the guard is the last resort.
        Translation translation = Translation.CreateUntranslated(
            Key(), Source("<--DO_NOT_TOUCH!--> says hello"), IntroducedVersion, Created).Value;

        // Act
        Action propose = () => translation.Propose(polish, Submitter, TranslationProposalOrigin.Save, null, Saved);

        // Assert
        propose.ShouldThrow<ArgumentException>();
        translation.WaitingProposalId.ShouldBeNull();
        translation.TranslatedText.ShouldBeNull();
    }

    [Fact]
    public void Propose_WithTheSamePlaceholderCountAsTheEnglish_ShouldAddTheProposal()
    {
        // Arrange
        Translation translation = Translation.CreateUntranslated(
            Key(), Source("<--DO_NOT_TOUCH!--> says hello"), IntroducedVersion, Created).Value;

        // Act
        TranslationProposal proposal = Propose(translation, "<--DO_NOT_TOUCH!--> wita!", Submitter, Saved);

        // Assert
        proposal.Text.Value.ShouldBe("<--DO_NOT_TOUCH!--> wita!");
    }

    [Fact]
    public void Propose_OnAnApprovedRow_ShouldKeepTheLiveTextAndTheStatus()
    {
        // Arrange: a save never changes what players get (spec 0014, Q1).
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski w grze", Submitter, Saved, Approved);

        // Act
        TranslationProposal waiting = Propose(translation, "Poprawka", OtherTranslator, Changed);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.Approved);
        translation.LiveProposalId.ShouldBe(live.Id);
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        translation.TranslatedText.ShouldBe("Polski w grze");
        translation.SubmittedById.ShouldBe(Submitter);
        translation.ApprovedById.ShouldBe(Approver);
    }

    [Fact]
    public void Propose_OnAnApprovedRowWithTheSameText_ShouldStillAddAProposal()
    {
        // Arrange: every save is a proposal (wiki Mechanizm-diff, owner decision of 2026-11-25).
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Polski", Submitter, Saved, Approved);

        // Act
        TranslationProposal waiting = Propose(translation, "Polski", OtherTranslator, Changed);

        // Assert
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        translation.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public void Propose_WhileAProposalWaits_ShouldReplaceIt()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Pierwszy", Submitter, Saved);

        // Act
        TranslationProposal second = Propose(translation, "Drugi", OtherTranslator, Changed);

        // Assert
        first.Outcome.ShouldBe(TranslationProposalOutcome.Replaced);
        first.DecidedAt.ShouldBe(Changed);
        first.DecidedById.ShouldBeNull();
        second.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        translation.WaitingProposalId.ShouldBe(second.Id);
        translation.TranslatedText.ShouldBe("Drugi");
        translation.SubmittedById.ShouldBe(OtherTranslator);
        translation.Status.ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public void Propose_WhenAnotherWriteDecidedTheWaitingProposalAfterTheRowWasRead_ShouldFailAsChangedMeanwhile()
    {
        // Arrange: another request replaced the proposal through its own copy of the row.
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Pierwszy", Submitter, Saved);
        first.MarkReplaced(Changed);

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "Drugi", OtherTranslator, TranslationProposalOrigin.Save, null, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.ChangedMeanwhile);
        translation.WaitingProposalId.ShouldBe(first.Id);
        translation.TranslatedText.ShouldBe("Pierwszy");
        translation.UpdatedAt.ShouldBe(Saved);
    }

    [Fact]
    public void Propose_OnANeedsReviewRow_ShouldKeepTheStatusAndThePreviousSource()
    {
        // Arrange: stale Polish never goes back into polish.txt under changed English (ADR-0047).
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Stary polski", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Act
        Propose(translation, "Nowy polski", OtherTranslator, Later);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.PreviousSourceText.ShouldBe("Old English");
        translation.TranslatedText.ShouldBe("Stary polski");
        translation.ProposalStampNeedsReview.ShouldBe(true);
    }

    [Fact]
    public void Propose_OnARemovedRow_ShouldFailAndAddNothing()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        translation.MarkRemoved(ChangeVersion, Changed);

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "Witaj", Submitter, TranslationProposalOrigin.Save, null, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotEditRemoved);
        translation.WaitingProposalId.ShouldBeNull();
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Fact]
    public void Propose_OnARowThePreviousRevisionWrote_ShouldFailAsOutOfStep()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Polski", Submitter, Saved);
        WriteAsThePreviousRevision(translation, Changed);

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "Nowy", Submitter, TranslationProposalOrigin.Save, null, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.OutOfStep);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Fact]
    public void Propose_OnARowLoadedWithoutItsWaitingProposal_ShouldThrowAndChangeNothing()
    {
        // Arrange: the import's load leaves the proposals out (ADR-0078); a save must never run on such a row,
        // or it could not mark the waiting proposal replaced.
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Pierwszy", Submitter, Saved);
        LeaveProposalsUnloaded(translation);

        // Act
        Action propose = () => translation.Propose("Drugi", Submitter, TranslationProposalOrigin.Save, null, Changed);

        // Assert
        propose.ShouldThrow<InvalidOperationException>();
        translation.WaitingProposalId.ShouldBe(first.Id);
        translation.TranslatedText.ShouldBe("Pierwszy");
        first.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void Propose_OnARowWithOnlyItsLiveProposalUnloaded_ShouldAddTheProposal()
    {
        // Arrange: a save reads only the waiting proposal; the live one is not needed.
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Polski", Submitter, Saved, Approved);
        LeaveProposalsUnloaded(translation, waiting: false, live: true);

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "Poprawka", OtherTranslator, TranslationProposalOrigin.Save, null, Changed);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.WaitingProposal.ShouldBeSameAs(result.Value);
    }

    [Fact]
    public void Propose_WhileAProposalWaits_ShouldHoldTheNewProposalAsTheWaitingOne()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        Propose(translation, "Pierwszy", Submitter, Saved);

        // Act
        TranslationProposal second = Propose(translation, "Drugi", OtherTranslator, Changed);

        // Assert
        translation.WaitingProposal.ShouldBeSameAs(second);
        translation.WaitingProposalId.ShouldBe(second.Id);
    }

    [Fact]
    public void ShownText_WhenAProposalWaits_ShouldBeTheWaitingText()
    {
        // Arrange: the form shows the newest save, not the live text (spec 0019).
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Polski w grze", Submitter, Saved, Approved);
        Propose(translation, "Poprawka", OtherTranslator, Changed);

        // Act
        string? shown = translation.ShownText;

        // Assert
        shown.ShouldBe("Poprawka");
        translation.TranslatedText.ShouldBe("Polski w grze");
    }

    [Fact]
    public void ShownText_WhenNothingWaits_ShouldBeTheLiveText()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Polski w grze", Submitter, Saved, Approved);

        // Act
        string? shown = translation.ShownText;

        // Assert
        shown.ShouldBe("Polski w grze");
    }

    [Fact]
    public void ShownText_OnAnUntranslatedRow_ShouldBeNull()
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        string? shown = translation.ShownText;

        // Assert
        shown.ShouldBeNull();
    }

    [Fact]
    public void ShownText_OnARowLoadedWithoutItsWaitingProposal_ShouldThrow()
    {
        // Arrange: without the proposal it would show the live text and hide the waiting one.
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Polski w grze", Submitter, Saved, Approved);
        Propose(translation, "Poprawka", OtherTranslator, Changed);
        LeaveProposalsUnloaded(translation);

        // Act
        Func<string?> read = () => translation.ShownText;

        // Assert
        read.ShouldThrow<InvalidOperationException>();
    }

    [Fact]
    public void Propose_AsACopyOfAnIdenticalText_ShouldNameTheProposalItCopies()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposalId copiedFrom = TranslationProposalId.Create();

        // Act
        TranslationProposal copy = translation.Propose(
            "Witaj", Submitter, TranslationProposalOrigin.IdenticalTextCopy, copiedFrom, Saved).Value;

        // Assert
        copy.Origin.ShouldBe(TranslationProposalOrigin.IdenticalTextCopy);
        copy.CopiedFromProposalId.ShouldBe(copiedFrom);
        copy.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Theory]
    [InlineData(TranslationProposalOrigin.Save, true)]
    [InlineData(TranslationProposalOrigin.IdenticalTextCopy, false)]
    public void Propose_WithACopyLinkThatDoesNotFitTheOrigin_ShouldThrow(TranslationProposalOrigin origin, bool withLink)
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposalId? copiedFrom = withLink ? TranslationProposalId.Create() : null;

        // Act
        Action propose = () => translation.Propose("Witaj", Submitter, origin, copiedFrom, Saved);

        // Assert
        propose.ShouldThrow<ArgumentException>();
    }

    [Theory]
    [InlineData(TranslationProposalOrigin.Backfill)]
    [InlineData(TranslationProposalOrigin.ApprovedAgain)]
    [InlineData(TranslationProposalOrigin.Unset)]
    public void Propose_WithAnOriginOnlyACopyOfAnApprovalOrTheMigrationWrites_ShouldThrow(TranslationProposalOrigin origin)
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        Action propose = () => translation.Propose("Witaj", Submitter, origin, null, Saved);

        // Assert
        propose.ShouldThrow<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Approve_TheWaitingProposal_ShouldMakeItTheLiveText()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Approved);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TookEffectBefore.ShouldBeFalse();
        translation.LiveProposal.ShouldBeSameAs(waiting);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        waiting.DecidedById.ShouldBe(Approver);
        waiting.DecidedAt.ShouldBe(Approved);
        translation.Status.ShouldBe(TranslationStatus.Approved);
        translation.LiveProposalId.ShouldBe(waiting.Id);
        translation.WaitingProposalId.ShouldBeNull();
        translation.TranslatedText.ShouldBe("Witaj");
        translation.SubmittedById.ShouldBe(Submitter);
        translation.ApprovedById.ShouldBe(Approver);
        translation.UpdatedAt.ShouldBe(Approved);
        translation.ProposalStampAt.ShouldBe(Approved);
    }

    [Fact]
    public void Approve_WhenAnotherWriteDecidedTheWaitingProposalAfterTheRowWasRead_ShouldFailAsChangedMeanwhile()
    {
        // Arrange: another reviewer approved it through their own copy of the row.
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        waiting.MarkApproved(OtherApprover, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.ChangedMeanwhile);
        translation.Status.ShouldBe(TranslationStatus.Draft);
        translation.LiveProposalId.ShouldBeNull();
        translation.UpdatedAt.ShouldBe(Saved);
    }

    [Fact]
    public void Approve_TheWaitingProposalOfAnApprovedRow_ShouldReplaceTheLiveText()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Stary", Submitter, Saved, Approved);
        TranslationProposal waiting = Propose(translation, "Nowy", OtherTranslator, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Changed, OtherApprover, Later);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.LiveProposalId.ShouldBe(waiting.Id);
        translation.TranslatedText.ShouldBe("Nowy");
        translation.SubmittedById.ShouldBe(OtherTranslator);
        translation.ApprovedById.ShouldBe(OtherApprover);
        translation.WaitingProposalId.ShouldBeNull();
    }

    [Fact]
    public void Approve_TheWaitingProposalOfANeedsReviewRow_ShouldClearTheInvalidation()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Stary polski", Submitter, Saved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Approved);
        TranslationProposal reworked = Propose(translation, "Nowy polski", Submitter, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(reworked.Id, Changed, Approver, Later);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.Status.ShouldBe(TranslationStatus.Approved);
        translation.PreviousSourceText.ShouldBeNull();
        translation.ProposalStampNeedsReview.ShouldBe(false);
    }

    [Fact]
    public void Approve_TheLiveTextOfANeedsReviewRow_ShouldAddAnApprovedCopyAndKeepTheWaitingProposal()
    {
        // Arrange: the old Polish still fits the new English (spec 0014: every approval is a history row).
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);
        TranslationProposal waiting = Propose(translation, "Poprawka", OtherTranslator, Later);
        DateTimeOffset approvedAgainAt = Later.AddHours(1);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, Later, OtherApprover, approvedAgainAt);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TookEffectBefore.ShouldBeFalse();
        TranslationProposal copy = translation.LiveProposal.ShouldNotBeNull();
        copy.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        copy.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        copy.Text.Value.ShouldBe("Polski");
        copy.AuthorId.ShouldBe(Submitter);
        copy.DecidedById.ShouldBe(OtherApprover);
        copy.DecidedAt.ShouldBe(approvedAgainAt);
        copy.CreatedAt.ShouldBe(approvedAgainAt);
        copy.WrittenAt.ShouldBe(live.WrittenAt);
        copy.CopiedFromProposalId.ShouldBe(live.Id);
        translation.LiveProposalId.ShouldBe(copy.Id);
        translation.Status.ShouldBe(TranslationStatus.Approved);
        translation.PreviousSourceText.ShouldBeNull();
        translation.ApprovedById.ShouldBe(OtherApprover);
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        live.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
    }

    [Fact]
    public void Approve_TheLiveTextOfAnApprovedRow_ShouldFailAsStale()
    {
        // Arrange: only a row in "Do ponownego sprawdzenia" is approved again.
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, Approved, OtherApprover, Changed);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.UpdatedAt.ShouldBe(Approved);
    }

    [Fact]
    public void Approve_AReplacedProposal_ShouldFailAsStaleAndChangeNothing()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Pierwszy", Submitter, Saved);
        TranslationProposal second = Propose(translation, "Drugi", Submitter, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(first.Id, Changed, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.WaitingProposalId.ShouldBe(second.Id);
        translation.Status.ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public void Approve_AProposalOfAnotherRow_ShouldFailAsStale()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        Propose(translation, "Witaj", Submitter, Saved);
        Translation otherRow = CreateUntranslated();
        TranslationProposal otherProposal = Propose(otherRow, "Inny", Submitter, Saved);

        // Act
        Result<TranslationApproval> result = translation.Approve(otherProposal.Id, Saved, Approver, Approved);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        otherProposal.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void Approve_AnUnknownProposal_ShouldFailAsStale()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        Propose(translation, "Witaj", Submitter, Saved);

        // Act
        Result<TranslationApproval> result = translation.Approve(TranslationProposalId.Create(), Saved, Approver, Approved);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Approve_FromAPageLoadedBeforeTheRowChanged_ShouldFailAsStale()
    {
        // Arrange: the page showed the row as it was before the new save.
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Pierwszy", Submitter, Saved);
        TranslationProposal second = Propose(translation, "Drugi", OtherTranslator, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(second.Id, Saved, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        second.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void Approve_ARepeatOfTheCallersOwnApproveThatTookEffect_ShouldSucceedAndChangeNothing()
    {
        // Arrange: the answer to the first approve was lost, so the website sends it again (spec 0014).
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.Approve(waiting.Id, Saved, Approver, Approved).IsSuccess.ShouldBeTrue();

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Changed);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TookEffectBefore.ShouldBeTrue();
        translation.LiveProposal.ShouldBeSameAs(waiting);
        translation.UpdatedAt.ShouldBe(Approved);
        waiting.DecidedAt.ShouldBe(Approved);
    }

    [Fact]
    public void Approve_ARepeatAfterAnImportMadeTheRowNeedsReview_ShouldSucceedAndKeepTheStatus()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.Approve(waiting.Id, Saved, Approver, Approved).IsSuccess.ShouldBeTrue();
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Later);

        // Assert
        result.Value.TookEffectBefore.ShouldBeTrue();
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Fact]
    public void Approve_ARepeatOfTheCallersOwnApprovalAgain_ShouldSucceedAndAddNoSecondCopy()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);
        translation.Approve(live.Id, Changed, OtherApprover, Later).IsSuccess.ShouldBeTrue();
        TranslationProposal copy = translation.LiveProposal!;

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, Changed, OtherApprover, Later.AddHours(1));

        // Assert
        result.Value.TookEffectBefore.ShouldBeTrue();
        translation.LiveProposal.ShouldBeSameAs(copy);
        translation.LiveProposalId.ShouldBe(copy.Id);
    }

    [Fact]
    public void Approve_ARepeatOfSomeoneElsesApproval_ShouldFailAsStale()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.Approve(waiting.Id, Saved, Approver, Approved).IsSuccess.ShouldBeTrue();

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, OtherApprover, Changed);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Approve_FromAPageLoadedAfterTheCallersOwnApproval_ShouldFailAsStaleOnceTheRowChanged()
    {
        // Arrange: the approval wrote its decided-at and UpdatedAt together, so a page loaded right after it
        // shows that time. A later save makes the page stale, and a decision at that time is no repeat.
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.Approve(waiting.Id, Saved, Approver, Approved).IsSuccess.ShouldBeTrue();
        Propose(translation, "Poprawka", OtherTranslator, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Approved, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Approve_ARepeatAfterSomeoneApprovedANewerProposal_ShouldFailAsStale()
    {
        // Arrange: a later decision on the row ends the repeat rule (spec 0014, "Retries").
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Pierwszy", Submitter, Saved);
        translation.Approve(first.Id, Saved, Approver, Approved).IsSuccess.ShouldBeTrue();
        TranslationProposal second = Propose(translation, "Drugi", OtherTranslator, Changed);
        translation.Approve(second.Id, Changed, OtherApprover, Later).IsSuccess.ShouldBeTrue();

        // Act
        Result<TranslationApproval> result = translation.Approve(first.Id, Saved, Approver, Later.AddHours(1));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Approve_WithoutTranslation_ShouldFail()
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        Result<TranslationApproval> result = translation.Approve(TranslationProposalId.Create(), Created, Approver, Changed);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotApproveWithoutTranslation);
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
    }

    [Fact]
    public void Approve_WhenRemoved_ShouldFailBeforeAnyOtherCheck()
    {
        // Arrange: the removed-row 422 comes before the repeat rules (spec 0014).
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Polski", Submitter, Saved);
        translation.MarkRemoved(ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotApproveRemoved);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void Approve_OnARowThePreviousRevisionWrote_ShouldFailAsOutOfStepEvenForARepeat()
    {
        // Arrange: the freeze is tested before the repeat rules (spec 0014, "Retries").
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.Approve(waiting.Id, Saved, Approver, Approved).IsSuccess.ShouldBeTrue();
        WriteAsThePreviousRevision(translation, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.OutOfStep);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Approve_OnARowLoadedWithoutOneOfItsProposals_ShouldThrowAndChangeNothing(bool waitingUnloaded, bool liveUnloaded)
    {
        // Arrange: the import's load leaves the proposals out (ADR-0078). Without the live one an approve would
        // miss the repeat rule; without the waiting one it would refuse a good page as stale.
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);
        TranslationProposal waiting = Propose(translation, "Nowy", Submitter, Changed);
        LeaveProposalsUnloaded(translation, waitingUnloaded, liveUnloaded);

        // Act
        Action approve = () => translation.Approve(waiting.Id, Changed, Approver, Later);

        // Assert
        approve.ShouldThrow<InvalidOperationException>();
        translation.LiveProposalId.ShouldBe(live.Id);
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void Approve_TheLiveTextAgain_ShouldHoldTheCopyAsTheLiveProposalAndKeepTheOldOneAsIs()
    {
        // Arrange: the copy is reached only through the row, so the row must hold it for EF to insert it.
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Act
        translation.Approve(live.Id, Changed, OtherApprover, Later).IsSuccess.ShouldBeTrue();

        // Assert
        TranslationProposal copy = translation.LiveProposal.ShouldNotBeNull();
        copy.ShouldNotBeSameAs(live);
        copy.CopiedFromProposalId.ShouldBe(live.Id);
        translation.LiveProposalId.ShouldBe(copy.Id);
        live.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
    }

    [Theory]
    [InlineData(ProposalFreeCall.SourceChange)]
    [InlineData(ProposalFreeCall.Removal)]
    [InlineData(ProposalFreeCall.Restore)]
    [InlineData(ProposalFreeCall.SaveCheck)]
    public void ImportWriteOrSaveCheck_OnARowLoadedWithoutItsProposals_ShouldNotNeedThem(ProposalFreeCall call)
    {
        // Arrange: these never read a proposal, so the import's load without proposals is enough (ADR-0078).
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Polski", Submitter, Saved, Approved);
        Propose(translation, "Nowy", OtherTranslator, Changed);
        LeaveProposalsUnloaded(translation);

        // Act
        Action act = call switch
        {
            ProposalFreeCall.SourceChange => () => translation.ApplySourceChange(Source("New English"), ChangeVersion, Later),
            ProposalFreeCall.Removal => () => translation.MarkRemoved(ChangeVersion, Later),
            ProposalFreeCall.Restore => () => translation.Restore(Later),
            ProposalFreeCall.SaveCheck => () => translation.CheckCanPropose(),
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, null),
        };

        // Assert
        act.ShouldNotThrow();
    }

    [Fact]
    public void ImportWrite_OnARowThePreviousRevisionWrote_ShouldKeepTheStampSoTheRowStaysOutOfStep()
    {
        // Arrange: the import still writes a frozen row; the stamp waits for #1388 (spec 0014).
        Translation translation = CreateUntranslated();
        Propose(translation, "Polski", Submitter, Saved);
        WriteAsThePreviousRevision(translation, Changed);

        // Act
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Later);

        // Assert
        translation.ProposalStampAt.ShouldBe(Saved);
        translation.ProposalStampNeedsReview.ShouldBe(false);
        translation.IsOutOfStep.ShouldBeTrue();
    }

    [Theory]
    [InlineData("source change")]
    [InlineData("removal")]
    [InlineData("restore")]
    public void ImportWrite_OnARowWithNoPolish_ShouldNeverFreezeItNorStampIt(string write)
    {
        // Arrange: a row with no Polish and no proposal has nothing to reconcile, and only the write that
        // adds its first proposal gives it a stamp (spec 0014, "The deploy window").
        Translation translation = CreateUntranslated();
        if (write == "restore")
        {
            translation.MarkRemoved(ChangeVersion, Saved);
        }

        WriteAsThePreviousRevision(translation, Changed);

        // Act
        switch (write)
        {
            case "source change":
                translation.ApplySourceChange(Source("New English"), ChangeVersion, Later);
                break;
            case "removal":
                translation.MarkRemoved(ChangeVersion, Later);
                break;
            default:
                translation.Restore(Later);
                break;
        }

        // Assert
        translation.IsOutOfStep.ShouldBeFalse();
        translation.ProposalStampAt.ShouldBeNull();
    }

    [Fact]
    public void Approve_AWaitingProposalFromAPageOlderThanTheCallersApprovalAgain_ShouldFailAsStale()
    {
        // Arrange: on a "Do ponownego sprawdzenia" row the caller approved the last approved text again; the
        // old page (browser Back, a second tab) still offers "Zatwierdź" for the waiting text. That is not a
        // repeat: the copy that went live copies the live text, not the waiting one (spec 0014, "Retries").
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Stary", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);
        TranslationProposal waiting = Propose(translation, "Nowy", OtherTranslator, Later);
        DateTimeOffset pageShowed = translation.UpdatedAt;
        translation.Approve(live.Id, pageShowed, Approver, Later.AddHours(1)).IsSuccess.ShouldBeTrue();
        TranslationProposal copy = translation.LiveProposal!;

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, pageShowed, Approver, Later.AddHours(2));

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        translation.LiveProposalId.ShouldBe(copy.Id);
    }

    [Fact]
    public void Approve_TheLiveTextAfterAnImportThatTookItsTimeBeforeTheApproval_ShouldFailAsStale()
    {
        // Arrange: the import took its time before the approval and wrote the row after it. A save follows,
        // then the admin clicks approve again on the page that showed the row after the import. That is a
        // new request, not a repeat of the approval (spec 0014, "Retries").
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Witaj", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Saved.AddHours(1));
        DateTimeOffset pageShowed = translation.UpdatedAt;
        Propose(translation, "Nowy", OtherTranslator, Later);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, pageShowed, Approver, Later.AddHours(1));

        // Assert
        pageShowed.ShouldBeGreaterThan(Approved);
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void AWrite_ShouldNeverMoveTheLastChangeBack(int hoursAfterTheLastChange)
    {
        // Arrange
        Translation translation = CreateUntranslated();
        Propose(translation, "Witaj", Submitter, Saved);
        DateTimeOffset at = Saved.AddHours(hoursAfterTheLastChange);

        // Act
        translation.ApplySourceChange(Source("New English"), ChangeVersion, at);

        // Assert
        translation.UpdatedAt.ShouldBe(at < Saved ? Saved.AddTicks(TimeSpan.TicksPerMicrosecond) : at);
        translation.ProposalStampAt.ShouldBe(translation.UpdatedAt);
    }

    [Fact]
    public void Approve_WithAClockBehindTheRow_ShouldGiveTheDecisionTheRowsNewLastChange()
    {
        // Arrange: the row's last change is later than the approver's clock, so the approval moves it one
        // microsecond forward. The decision must carry that same time, or a retry from the same page is no
        // repeat (spec 0014, "Retries").
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Later);
        DateTimeOffset pageShowed = translation.UpdatedAt;
        translation.Approve(waiting.Id, pageShowed, Approver, Saved);

        // Act
        Result<TranslationApproval> retry = translation.Approve(waiting.Id, pageShowed, Approver, Later.AddHours(1));

        // Assert
        translation.UpdatedAt.ShouldBe(Later.AddTicks(TimeSpan.TicksPerMicrosecond));
        waiting.DecidedAt.ShouldBe(translation.UpdatedAt);
        retry.Value.TookEffectBefore.ShouldBeTrue();
    }

    [Fact]
    public void Approve_TheLiveTextAgainWithAClockBehindTheRow_ShouldGiveTheCopyTheRowsNewLastChange()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Witaj", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Later);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, translation.UpdatedAt, Approver, Changed);

        // Assert
        TranslationProposal copy = translation.LiveProposal.ShouldNotBeNull();
        translation.UpdatedAt.ShouldBe(Later.AddTicks(TimeSpan.TicksPerMicrosecond));
        copy.CreatedAt.ShouldBe(translation.UpdatedAt);
        copy.DecidedAt.ShouldBe(translation.UpdatedAt);
    }

    [Fact]
    public void Propose_WithAClockBehindTheRow_ShouldGiveBothProposalsTheRowsNewLastChange()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Later);

        // Act
        TranslationProposal proposal = Propose(translation, "Cześć", OtherTranslator, Saved);

        // Assert
        translation.UpdatedAt.ShouldBe(Later.AddTicks(TimeSpan.TicksPerMicrosecond));
        proposal.CreatedAt.ShouldBe(translation.UpdatedAt);
        waiting.DecidedAt.ShouldBe(translation.UpdatedAt);
    }

    [Fact]
    public void Approve_AnotherRowsProposalThatTheLiveCopyCopies_ShouldFailAsStale()
    {
        // Arrange: the live text is the caller's approved copy of an identical text from another row. Only an
        // approval again of this row's own live text counts as a repeat of it.
        Translation source = CreateUntranslated();
        TranslationProposal original = Propose(source, "Włócznia", Submitter, Saved);
        Translation twin = Translation.CreateUntranslated(
            FragmentKey.Create(620756992, 1002).Value, Source("Old English"), IntroducedVersion, Created).Value;
        TranslationProposal copied = twin.Propose(
            "Włócznia", Submitter, TranslationProposalOrigin.IdenticalTextCopy, original.Id, Saved).Value;
        DateTimeOffset pageShowed = twin.UpdatedAt;
        twin.Approve(copied.Id, pageShowed, Approver, Approved).IsSuccess.ShouldBeTrue();

        // Act
        Result<TranslationApproval> result = twin.Approve(original.Id, pageShowed, Approver, Later);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Propose_SecondSaveOnANewRow_ShouldKeepItInStep()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal first = Propose(translation, "Pierwszy", Submitter, Saved);

        // Act
        Propose(translation, "Drugi", Submitter, Changed);

        // Assert
        translation.IsOutOfStep.ShouldBeFalse();
        translation.ProposalStampAt.ShouldBe(Changed);
    }

    public enum ProposalFreeCall
    {
        SourceChange,
        Removal,
        Restore,
        SaveCheck,
    }

    private static FragmentKey Key() => FragmentKey.Create(620756992, 1001).Value;

    private static TranslationSource Source(string text) => TranslationSource.Create(text, null, null).Value;

    private static Translation CreateUntranslated()
        => Translation.CreateUntranslated(Key(), Source("Old English"), IntroducedVersion, Created).Value;

    /// <summary>A save. It replaces the row's waiting proposal when one waits.</summary>
    private static TranslationProposal Propose(Translation translation, string text, TranslatorId author, DateTimeOffset at)
        => translation.Propose(text, author, TranslationProposalOrigin.Save, null, at).Value;

    /// <summary>A saved text approved at once, so the row has a live text.</summary>
    private static TranslationProposal ApproveNew(
        Translation translation, string text, TranslatorId author, DateTimeOffset savedAt, DateTimeOffset approvedAt)
    {
        TranslationProposal proposal = Propose(translation, text, author, savedAt);
        Result<TranslationApproval> approval = translation.Approve(proposal.Id, savedAt, Approver, approvedAt);
        return approval.IsSuccess
            ? proposal
            : throw new InvalidOperationException($"The arrange step could not approve: {approval.Error.Code}.");
    }

    /// <summary>
    /// Plays the import's load (ADR-0078): the row keeps its proposal ids, but the proposals are not there.
    /// </summary>
    private static void LeaveProposalsUnloaded(Translation translation, bool waiting = true, bool live = true)
    {
        if (waiting)
        {
            typeof(Translation).GetProperty(nameof(Translation.WaitingProposal))!.SetValue(translation, null);
        }

        if (live)
        {
            typeof(Translation).GetProperty(nameof(Translation.LiveProposal))!.SetValue(translation, null);
        }
    }

    /// <summary>
    /// Plays a write of the previous app revision, which moves <c>UpdatedAt</c> and never the stamp, because
    /// it does not map the stamp columns (spec 0014, "The deploy window").
    /// </summary>
    private static void WriteAsThePreviousRevision(Translation translation, DateTimeOffset at)
    {
        PropertyInfo updatedAt = typeof(Translation).GetProperty(nameof(Translation.UpdatedAt))!;
        updatedAt.SetValue(translation, at);
    }
}

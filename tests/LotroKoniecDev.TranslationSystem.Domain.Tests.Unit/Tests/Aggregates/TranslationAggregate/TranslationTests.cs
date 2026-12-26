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
/// <c>UpdatedAt</c> and hide the stale-page cases (spec 0014).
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
    public void Create_WithValidInputs_ShouldStartUntranslated()
    {
        // Act
        Result<Translation> result = Translation.Create(Key(), Source("Hello"), IntroducedVersion, Created);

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
    }

    [Fact]
    public void Create_WithEnglishThatHasNothingToTranslate_ShouldStartAsNothingToTranslate()
    {
        // Act
        Result<Translation> result = Translation.Create(Key(), Source("DNT - Blah!"), IntroducedVersion, Created);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        result.Value.TranslatedText.ShouldBeNull();
    }

    [Theory]
    [InlineData("Old English", "...", TranslationStatus.NothingToTranslate)]
    [InlineData("...", "New English", TranslationStatus.Untranslated)]
    [InlineData("...", "TBD", TranslationStatus.NothingToTranslate)]
    public void ApplySourceChange_OnARowWithNoPolish_ShouldJudgeTheNewEnglishAgain(
        string oldEnglish, string newEnglish, TranslationStatus expected)
    {
        // Arrange
        Translation translation = Translation.Create(Key(), Source(oldEnglish), IntroducedVersion, Created).Value;

        // Act
        translation.ApplySourceChange(Source(newEnglish), ChangeVersion, Changed);

        // Assert
        translation.Status.ShouldBe(expected);
        translation.Source.Text.ShouldBe(newEnglish);
        translation.PreviousSourceText.ShouldBeNull();
        translation.LastSourceChangeInVersion.ShouldBe(ChangeVersion);
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Fact]
    public void ApplySourceChange_ToNothingToTranslateWhileAProposalWaits_ShouldInvalidateAndKeepThePolish()
    {
        // Arrange: nothing replaces a text a person wrote (#1421).
        Translation translation = CreateUntranslated();
        Propose(translation, "Stary polski", Submitter, Saved);

        // Act
        translation.ApplySourceChange(Source("..."), ChangeVersion, Changed);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.TranslatedText.ShouldBe("Stary polski");
        translation.PreviousSourceText.ShouldBe("Old English");
    }

    [Fact]
    public void ApplySourceChange_ToNothingToTranslateOnANeedsReviewRow_ShouldStayNeedsReview()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Stary polski", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("Reworded once"), ChangeVersion, Changed);

        // Act
        translation.ApplySourceChange(Source("..."), ChangeVersion, Later);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.TranslatedText.ShouldBe("Stary polski");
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
    public void ApplySourceChange_OnAnApprovedRow_ShouldInvalidateAndKeepTheLiveProposal()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);

        // Act
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.LiveProposalId.ShouldBe(live.Id);
        translation.UpdatedAt.ShouldBe(Changed);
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
        translation.UpdatedAt.ShouldBe(Later);
    }

    [Fact]
    public void Restore_OnARowWithNothingToTranslate_ShouldKeepTheStatus()
    {
        // Arrange
        Translation translation = Translation.Create(Key(), Source("..."), IntroducedVersion, Created).Value;
        translation.MarkRemoved(ChangeVersion, Changed);

        // Act
        translation.Restore(Later);

        // Assert
        translation.IsRemoved.ShouldBeFalse();
        translation.Status.ShouldBe(TranslationStatus.NothingToTranslate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplyNothingToTranslateRule_OnAnOldRowWhoseEnglishMatches_ShouldGiveTheStatus(bool removed)
    {
        // Arrange
        Translation translation = CreateStoredBeforeTheRule("...");
        if (removed)
        {
            translation.MarkRemoved(ChangeVersion, Changed);
        }

        // Act
        bool changed = translation.ApplyNothingToTranslateRule(Later);

        // Assert
        changed.ShouldBeTrue();
        translation.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        translation.IsRemoved.ShouldBe(removed);
        translation.UpdatedAt.ShouldBe(Later);
    }

    [Fact]
    public void ApplyNothingToTranslateRule_WithAClockBehindTheRow_ShouldMoveTheLastChangeForward()
    {
        // Arrange
        Translation translation = CreateStoredBeforeTheRule("...");
        translation.MarkRemoved(ChangeVersion, Later);

        // Act
        translation.ApplyNothingToTranslateRule(Changed);

        // Assert
        translation.UpdatedAt.ShouldBe(Later.AddTicks(TimeSpan.TicksPerMicrosecond));
    }

    [Fact]
    public void ApplyNothingToTranslateRule_OnEnglishWithText_ShouldLeaveTheRowAsItIs()
    {
        // Arrange
        Translation translation = CreateUntranslated();

        // Act
        bool changed = translation.ApplyNothingToTranslateRule(Later);

        // Assert
        changed.ShouldBeFalse();
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
        translation.UpdatedAt.ShouldBe(Created);
    }

    [Fact]
    public void ApplyNothingToTranslateRule_OnARowThatHasTheStatus_ShouldLeaveTheRowAsItIs()
    {
        // Arrange
        Translation translation = Translation.Create(Key(), Source("..."), IntroducedVersion, Created).Value;

        // Act
        bool changed = translation.ApplyNothingToTranslateRule(Later);

        // Assert
        changed.ShouldBeFalse();
        translation.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        translation.UpdatedAt.ShouldBe(Created);
    }

    [Theory]
    [InlineData(TranslationStatus.Draft)]
    [InlineData(TranslationStatus.Approved)]
    [InlineData(TranslationStatus.NeedsReview)]
    public void ApplyNothingToTranslateRule_OnARowWithPolishWhoseEnglishMatches_ShouldLeaveTheRowAsItIs(
        TranslationStatus status)
    {
        // Arrange
        Translation translation = CreateStoredBeforeTheRule("...");
        if (status is TranslationStatus.Draft)
        {
            Propose(translation, "…", Submitter, Saved);
        }
        else
        {
            ApproveNew(translation, "…", Submitter, Saved, Approved);
        }

        if (status is TranslationStatus.NeedsReview)
        {
            translation.ApplySourceChange(Source("TBD"), ChangeVersion, Changed);
        }

        DateTimeOffset lastChange = translation.UpdatedAt;

        // Act
        bool changed = translation.ApplyNothingToTranslateRule(Later);

        // Assert
        changed.ShouldBeFalse();
        translation.Status.ShouldBe(status);
        translation.TranslatedText.ShouldBe("…");
        translation.UpdatedAt.ShouldBe(lastChange);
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
        Translation translation = Translation.Create(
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

    [Fact]
    public void Propose_TextWithACharacterTheGameDoesNotUse_ShouldThrowAndLeaveTheRowUntouched()
    {
        // Arrange: the handlers take these characters out first; the guard stops a path that forgets to.
        Translation translation = CreateUntranslated();

        // Act
        Action propose = () => translation.Propose("Witaj\u0007", Submitter, TranslationProposalOrigin.Save, null, Saved);

        // Assert
        propose.ShouldThrow<ArgumentException>();
        translation.TranslatedText.ShouldBeNull();
        translation.WaitingProposalId.ShouldBeNull();
    }

    [Theory]
    [InlineData("Witaj")]
    [InlineData("<--DO_NOT_TOUCH!--> i <--DO_NOT_TOUCH!-->")]
    public void Propose_WithADifferentPlaceholderCountThanTheEnglish_ShouldThrowAndLeaveTheRowUntouched(string polish)
    {
        // Arrange: the handler refuses this with a 400 first (#1437); the guard is the last resort.
        Translation translation = Translation.Create(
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
        Translation translation = Translation.Create(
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
        // Arrange: the save's handler stops before this method when the row already shows the text (#1589).
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Polski", Submitter, Saved, Approved);

        // Act
        TranslationProposal waiting = Propose(translation, "Polski", OtherTranslator, Changed);

        // Assert
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        translation.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Theory]
    [InlineData("Czeka", true)]
    [InlineData("Czeka\r\n", true)]
    [InlineData("W grze", false)]
    [InlineData("czeka", false)]
    [InlineData("Czeka ", false)]
    public void Shows_WhileAProposalWaits_ShouldCompareWithTheWaitingTextAsASaveStoresIt(string typedText, bool expected)
    {
        // Arrange
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "W grze", Submitter, Saved, Approved);
        Propose(translation, "Czeka", OtherTranslator, Changed);

        // Act & Assert
        translation.Shows(typedText).ShouldBe(expected);
    }

    [Fact]
    public void Shows_WithNothingWaiting_ShouldCompareWithTheLiveText()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "W grze", Submitter, Saved, Approved);

        // Act & Assert
        translation.Shows("W grze").ShouldBeTrue();
    }

    [Fact]
    public void Shows_OnAnUntranslatedRow_ShouldBeFalse()
    {
        // Act & Assert: an empty field is no text either, so an empty save still reaches its refusal.
        CreateUntranslated().Shows(string.Empty).ShouldBeFalse();
    }

    [Fact]
    public void Shows_WhenTheEnglishEndsWithALineBreak_ShouldCountATrailingLineBreakAsADifference()
    {
        // Arrange: such a row keeps the Polish line breaks (#1476).
        Translation translation = Translation.Create(Key(), Source("Line one\n"), IntroducedVersion, Created).Value;
        Propose(translation, "Linia pierwsza", Submitter, Saved);

        // Act & Assert
        translation.Shows("Linia pierwsza\n").ShouldBeFalse();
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
    public void Propose_OnARowWithNothingToTranslate_ShouldFailAndAddNothing()
    {
        // Arrange
        Translation translation = Translation.Create(Key(), Source("..."), IntroducedVersion, Created).Value;

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "Witaj", Submitter, TranslationProposalOrigin.Save, null, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotEditNothingToTranslate);
        translation.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        translation.WaitingProposalId.ShouldBeNull();
        translation.TranslatedText.ShouldBeNull();
        translation.UpdatedAt.ShouldBe(Created);
    }

    [Fact]
    public void Propose_OnARemovedRowWithNothingToTranslate_ShouldFailAsRemoved()
    {
        // Arrange
        Translation translation = Translation.Create(Key(), Source("..."), IntroducedVersion, Created).Value;
        translation.MarkRemoved(ChangeVersion, Changed);

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "Witaj", Submitter, TranslationProposalOrigin.Save, null, Later);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotEditRemoved);
    }

    [Fact]
    public void Propose_OnARowWithPolishWhoseEnglishNowHasNothingToTranslate_ShouldAddTheProposal()
    {
        // Arrange: the status refuses a save, never the English, so such a row can still be corrected (#1421).
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Stary polski", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("..."), ChangeVersion, Changed);

        // Act
        Result<TranslationProposal> result = translation.Propose(
            "…", Submitter, TranslationProposalOrigin.Save, null, Later);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.WaitingProposalId.ShouldBe(result.Value.Id);
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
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
    public void Approve_AnOlderApprovedProposalOfANeedsReviewRow_ShouldFailAsStaleAndKeepTheLiveText()
    {
        // Arrange: only the last approved text can be approved again. An older one is a restore (#50).
        Translation translation = CreateUntranslated();
        TranslationProposal older = ApproveNew(translation, "Pierwszy", Submitter, Saved, Approved);
        TranslationProposal live = ApproveNew(translation, "Drugi", Submitter, Approved.AddHours(1), Approved.AddHours(2));
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(older.Id, Changed, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.LiveProposal.ShouldBeSameAs(live);
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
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

    [Theory]
    [InlineData("Hello", "Witaj", "Hello, <--DO_NOT_TOUCH!-->", 1, 0)]
    [InlineData("Hello, <--DO_NOT_TOUCH!-->", "Witaj, <--DO_NOT_TOUCH!-->", "Hello", 0, 1)]
    [InlineData("<--DO_NOT_TOUCH!--> of <--DO_NOT_TOUCH!-->", "<--DO_NOT_TOUCH!--> z <--DO_NOT_TOUCH!-->", "<--DO_NOT_TOUCH!-->", 1, 2)]
    public void Approve_AWaitingTextWithAnotherMarkerCountThanTheNewEnglish_ShouldFailAndChangeNothing(
        string oldEnglish, string polish, string newEnglish, int englishCount, int polishCount)
    {
        // Arrange: the save fitted the English of its time, then an import changed the number of markers (#1524).
        Translation translation = CreateUntranslated(oldEnglish);
        TranslationProposal waiting = Propose(translation, polish, Submitter, Saved);
        translation.ApplySourceChange(Source(newEnglish), ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Changed, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(
            DomainErrors.TranslationEntity.TranslatedTextProperty.PlaceholderCountMismatch(englishCount, polishCount));
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        translation.WaitingProposal.ShouldBeSameAs(waiting);
        translation.LiveProposal.ShouldBeNull();
        translation.ApprovedById.ShouldBeNull();
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.PreviousSourceText.ShouldBe(oldEnglish);
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Theory]
    [InlineData("Hello", "Witaj", "Hello, <--DO_NOT_TOUCH!-->", 1, 0)]
    [InlineData("Hello, <--DO_NOT_TOUCH!-->", "Witaj, <--DO_NOT_TOUCH!-->", "Hello", 0, 1)]
    public void Approve_TheLiveTextWithAnotherMarkerCountThanTheNewEnglish_ShouldFailAndAddNoCopy(
        string oldEnglish, string polish, string newEnglish, int englishCount, int polishCount)
    {
        // Arrange
        Translation translation = CreateUntranslated(oldEnglish);
        TranslationProposal live = ApproveNew(translation, polish, Submitter, Saved, Approved);
        translation.ApplySourceChange(Source(newEnglish), ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, Changed, OtherApprover, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(
            DomainErrors.TranslationEntity.TranslatedTextProperty.PlaceholderCountMismatch(englishCount, polishCount));
        translation.LiveProposal.ShouldBeSameAs(live);
        translation.ApprovedById.ShouldBe(Approver);
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.PreviousSourceText.ShouldBe(oldEnglish);
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Fact]
    public void Approve_TheLiveTextWhoseMarkersStillFitTheNewEnglish_ShouldApproveItAgain()
    {
        // Arrange
        Translation translation = CreateUntranslated("Hello, <--DO_NOT_TOUCH!-->");
        TranslationProposal live = ApproveNew(translation, "Witaj, <--DO_NOT_TOUCH!-->", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("Hello there, <--DO_NOT_TOUCH!-->"), ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, Changed, Approver, Later);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public void Approve_AWaitingTextThatFitsOverALiveTextThatDoesNot_ShouldPublishTheWaitingText()
    {
        // Arrange: the check reads the text the reviewer approves, not the live text the row shows.
        Translation translation = CreateUntranslated("Hello");
        ApproveNew(translation, "Witaj", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("Hello, <--DO_NOT_TOUCH!-->"), ChangeVersion, Changed);
        TranslationProposal waiting = Propose(translation, "Witaj, <--DO_NOT_TOUCH!-->", OtherTranslator, Later);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Later, Approver, Later.AddHours(1));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.LiveProposal.ShouldBeSameAs(waiting);
        translation.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public void Approve_ALiveTextThatDoesNotFitUnderAWaitingTextThatDoes_ShouldFailAndKeepBoth()
    {
        // Arrange
        Translation translation = CreateUntranslated("Hello");
        TranslationProposal live = ApproveNew(translation, "Witaj", Submitter, Saved, Approved);
        translation.ApplySourceChange(Source("Hello, <--DO_NOT_TOUCH!-->"), ChangeVersion, Changed);
        TranslationProposal waiting = Propose(translation, "Witaj, <--DO_NOT_TOUCH!-->", OtherTranslator, Later);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, Later, Approver, Later.AddHours(1));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.TranslatedTextProperty.PlaceholderCountMismatch(1, 0));
        translation.LiveProposal.ShouldBeSameAs(live);
        translation.WaitingProposal.ShouldBeSameAs(waiting);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void Approve_ARepeatAfterAnImportChangedTheMarkerCount_ShouldSucceedAndKeepTheStatus()
    {
        // Arrange: the first approve took effect, so its retry is no new decision about the text (spec 0014, "Retries").
        Translation translation = CreateUntranslated("Hello");
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.Approve(waiting.Id, Saved, Approver, Approved).IsSuccess.ShouldBeTrue();
        translation.ApplySourceChange(Source("Hello, <--DO_NOT_TOUCH!-->"), ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Later);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TookEffectBefore.ShouldBeTrue();
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
    }

    [Fact]
    public void Approve_FromAPageLoadedBeforeAnImportChangedTheMarkerCount_ShouldFailAsStale()
    {
        // Arrange: the reviewer has not seen the new English, so the page is stale first.
        Translation translation = CreateUntranslated("Hello");
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.ApplySourceChange(Source("Hello, <--DO_NOT_TOUCH!-->"), ChangeVersion, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Saved, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Approve_AProposalAnotherWriteDecidedWithAnotherMarkerCount_ShouldFailAsChangedMeanwhile()
    {
        // Arrange
        Translation translation = CreateUntranslated("Hello");
        TranslationProposal waiting = Propose(translation, "Witaj", Submitter, Saved);
        translation.ApplySourceChange(Source("Hello, <--DO_NOT_TOUCH!-->"), ChangeVersion, Changed);
        waiting.MarkApproved(OtherApprover, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(waiting.Id, Changed, Approver, Later);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationEntity.ChangedMeanwhile);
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
        Translation twin = Translation.Create(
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
    public void Approve_AnOlderApprovedProposal_ShouldMakeACopyOfItTheLiveText()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal older = ApproveNew(translation, "Stary", Submitter, Saved, Approved);
        TranslationProposal newer = ApproveNew(translation, "Nowy", OtherTranslator, Changed, Changed.AddHours(1));

        // Act
        Result<TranslationApproval> result = translation.Approve(
            older.Id, translation.UpdatedAt, OtherApprover, Later, older);

        // Assert: the text keeps its author and the time it was written, and names who put it back.
        result.Value.TookEffectBefore.ShouldBeFalse();
        TranslationProposal copy = translation.LiveProposal.ShouldNotBeNull();
        copy.Id.ShouldNotBe(older.Id);
        copy.TranslationId.ShouldBe(translation.Id);
        copy.Text.Value.ShouldBe("Stary");
        copy.Origin.ShouldBe(TranslationProposalOrigin.OlderVersionPutBack);
        copy.CopiedFromProposalId.ShouldBe(older.Id);
        copy.AuthorId.ShouldBe(Submitter);
        copy.WrittenAt.ShouldBe(older.WrittenAt);
        copy.CreatedAt.ShouldBe(Later);
        copy.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        copy.DecidedById.ShouldBe(OtherApprover);
        copy.DecidedAt.ShouldBe(Later);
        translation.LiveProposalId.ShouldBe(copy.Id);
        translation.TranslatedText.ShouldBe("Stary");
        translation.SubmittedById.ShouldBe(Submitter);
        translation.ApprovedById.ShouldBe(OtherApprover);
        translation.Status.ShouldBe(TranslationStatus.Approved);
        translation.UpdatedAt.ShouldBe(Later);
        older.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        older.DecidedAt.ShouldBe(Approved);
        newer.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
    }

    [Fact]
    public void Approve_AnOlderApprovedProposalWhileAnotherWaits_ShouldKeepTheWaitingProposal()
    {
        // Arrange
        (Translation translation, TranslationProposal older) = CreateWithAnOlderApprovedText();
        TranslationProposal waiting = Propose(translation, "Czeka", OtherTranslator, Later);

        // Act
        Result<TranslationApproval> result = translation.Approve(
            older.Id, translation.UpdatedAt, Approver, Later.AddHours(1), older);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.TranslatedText.ShouldBe("Stary");
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public void Approve_AnOlderApprovedProposalOfANeedsReviewRow_ShouldClearTheInvalidation()
    {
        // Arrange
        (Translation translation, TranslationProposal older) = CreateWithAnOlderApprovedText();
        translation.ApplySourceChange(Source("New English"), ChangeVersion, Later);

        // Act
        Result<TranslationApproval> result = translation.Approve(
            older.Id, translation.UpdatedAt, Approver, Later.AddHours(1), older);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.Status.ShouldBe(TranslationStatus.Approved);
        translation.PreviousSourceText.ShouldBeNull();
        translation.TranslatedText.ShouldBe("Stary");
    }

    [Fact]
    public void Approve_AnOlderReplacedProposal_ShouldFailAsStaleAndChangeNothing()
    {
        // Arrange: a draft nobody approved was never in the game, so it cannot be put back (spec 0014).
        Translation translation = CreateUntranslated();
        TranslationProposal replaced = Propose(translation, "Szkic", Submitter, Saved);
        TranslationProposal live = ApproveNew(translation, "Nowy", OtherTranslator, Approved, Changed);

        // Act
        Result<TranslationApproval> result = translation.Approve(
            replaced.Id, translation.UpdatedAt, Approver, Later, replaced);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.LiveProposalId.ShouldBe(live.Id);
        translation.UpdatedAt.ShouldBe(Changed);
    }

    [Fact]
    public void Approve_TheLiveProposalOfAnApprovedRowPassedAsTheOlderOne_ShouldFailAsStale()
    {
        // Arrange: a copy of the text that is already in the game would only add an empty step to the history.
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Polski", Submitter, Saved, Approved);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, translation.UpdatedAt, Approver, Later, live);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.LiveProposalId.ShouldBe(live.Id);
    }

    [Fact]
    public void Approve_AnOlderApprovedProposalOfAnotherRow_ShouldFailAsStale()
    {
        // Arrange
        (Translation translation, _) = CreateWithAnOlderApprovedText();
        (_, TranslationProposal olderOfAnotherRow) = CreateWithAnOlderApprovedText();

        // Act
        Result<TranslationApproval> result = translation.Approve(
            olderOfAnotherRow.Id, translation.UpdatedAt, Approver, Later, olderOfAnotherRow);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.TranslatedText.ShouldBe("Nowy");
    }

    [Fact]
    public void Approve_AnOlderApprovedProposalThatIsNotTheNamedOne_ShouldFailAsStale()
    {
        // Arrange
        (Translation translation, TranslationProposal older) = CreateWithAnOlderApprovedText();

        // Act
        Result<TranslationApproval> result = translation.Approve(
            TranslationProposalId.Create(), translation.UpdatedAt, Approver, Later, older);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.TranslatedText.ShouldBe("Nowy");
    }

    [Fact]
    public void Approve_AnOlderApprovedProposalFromAPageLoadedBeforeTheRowChanged_ShouldFailAsStale()
    {
        // Arrange: the page showed the row before the newer text was approved.
        Translation translation = CreateUntranslated();
        TranslationProposal older = ApproveNew(translation, "Stary", Submitter, Saved, Approved);
        ApproveNew(translation, "Nowy", OtherTranslator, Changed, Changed.AddHours(1));

        // Act
        Result<TranslationApproval> result = translation.Approve(older.Id, Changed, OtherApprover, Later, older);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.TranslatedText.ShouldBe("Nowy");
    }

    [Theory]
    [InlineData("New English with <--DO_NOT_TOUCH!--> now", "Stary", 1, 0)]
    [InlineData("New English", "Stary <--DO_NOT_TOUCH!-->", 0, 1)]
    public void Approve_AnOlderApprovedProposalWhoseMarkerCountDiffersFromTheEnglish_ShouldFailAndChangeNothing(
        string newEnglish, string olderPolish, int englishCount, int polishCount)
    {
        // Arrange: the English changed after the older text was approved, and the patcher would skip the row.
        string oldEnglish = polishCount == 0 ? "Old English" : "Old English with <--DO_NOT_TOUCH!-->";
        Translation translation = Translation.Create(Key(), Source(oldEnglish), IntroducedVersion, Created).Value;
        TranslationProposal older = ApproveNew(translation, olderPolish, Submitter, Saved, Approved);
        translation.ApplySourceChange(Source(newEnglish), ChangeVersion, Changed);
        string newerPolish = englishCount == 0 ? "Nowy" : "Nowy <--DO_NOT_TOUCH!-->";
        TranslationProposal newer = ApproveNew(
            translation, newerPolish, OtherTranslator, Changed.AddHours(1), Changed.AddHours(2));

        // Act
        Result<TranslationApproval> result = translation.Approve(
            older.Id, translation.UpdatedAt, OtherApprover, Later, older);

        // Assert
        result.Error.ShouldBe(
            DomainErrors.TranslationEntity.TranslatedTextProperty.PlaceholderCountMismatch(englishCount, polishCount));
        translation.LiveProposalId.ShouldBe(newer.Id);
        translation.TranslatedText.ShouldBe(newerPolish);
        translation.UpdatedAt.ShouldBe(Changed.AddHours(2));
    }

    [Fact]
    public void Approve_ARepeatOfTheCallersOwnRestore_ShouldSucceedAndAddNoSecondCopy()
    {
        // Arrange
        (Translation translation, TranslationProposal older) = CreateWithAnOlderApprovedText();
        DateTimeOffset pageShowed = translation.UpdatedAt;
        translation.Approve(older.Id, pageShowed, OtherApprover, Later, older).IsSuccess.ShouldBeTrue();
        TranslationProposalId? copyId = translation.LiveProposalId;

        // Act
        Result<TranslationApproval> repeat = translation.Approve(
            older.Id, pageShowed, OtherApprover, Later.AddHours(1), older);

        // Assert
        repeat.Value.TookEffectBefore.ShouldBeTrue();
        translation.LiveProposalId.ShouldBe(copyId);
        translation.UpdatedAt.ShouldBe(Later);
    }

    [Fact]
    public void Approve_ARepeatOfSomeoneElsesRestore_ShouldFailAsStale()
    {
        // Arrange
        (Translation translation, TranslationProposal older) = CreateWithAnOlderApprovedText();
        DateTimeOffset pageShowed = translation.UpdatedAt;
        translation.Approve(older.Id, pageShowed, OtherApprover, Later, older).IsSuccess.ShouldBeTrue();

        // Act
        Result<TranslationApproval> result = translation.Approve(older.Id, pageShowed, Approver, Later.AddHours(1), older);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Approve_AnOlderApprovedProposalOfARemovedRow_ShouldFailBeforeAnyOtherCheck()
    {
        // Arrange
        (Translation translation, TranslationProposal older) = CreateWithAnOlderApprovedText();
        translation.MarkRemoved(ChangeVersion, Later);

        // Act
        Result<TranslationApproval> result = translation.Approve(older.Id, Changed, Approver, Later.AddHours(1), older);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotApproveRemoved);
        translation.TranslatedText.ShouldBe("Nowy");
    }

    private static FragmentKey Key() => FragmentKey.Create(620756992, 1001).Value;

    private static TranslationSource Source(string text) => TranslationSource.Create(text, null, null).Value;

    private static Translation CreateUntranslated(string source = "Old English")
        => Translation.Create(Key(), Source(source), IntroducedVersion, Created).Value;

    /// <summary>
    /// A row an import stored before #1421: untranslated, whatever its English is. The domain builds no such row
    /// any more, so the status is set the way EF sets it on a load.
    /// </summary>
    private static Translation CreateStoredBeforeTheRule(string english)
    {
        Translation translation = Translation.Create(Key(), Source(english), IntroducedVersion, Created).Value;
        typeof(Translation).GetProperty(nameof(Translation.Status))!
            .SetValue(translation, TranslationStatus.Untranslated);
        return translation;
    }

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

    /// <summary>A row whose live text "Nowy" took the place of the approved text "Stary".</summary>
    private static (Translation Translation, TranslationProposal Older) CreateWithAnOlderApprovedText()
    {
        Translation translation = CreateUntranslated();
        TranslationProposal older = ApproveNew(translation, "Stary", Submitter, Saved, Approved);
        ApproveNew(translation, "Nowy", OtherTranslator, Changed, Changed.AddHours(1));
        return (translation, older);
    }
}

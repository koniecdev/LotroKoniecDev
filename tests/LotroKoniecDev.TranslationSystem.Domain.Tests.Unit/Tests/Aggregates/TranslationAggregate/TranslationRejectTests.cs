using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.TranslationAggregate;

/// <summary>The send-back of a waiting text (#1345, spec 0014), and everything that ends its label.</summary>
public sealed class TranslationRejectTests
{
    private const string NothingToTranslateEnglish = "...";
    private static readonly DateTimeOffset Created = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Saved = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Approved = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Changed = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Corrected = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SentBack = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly GameVersionId IntroducedVersion = GameVersionId.Create();
    private static readonly GameVersionId ChangeVersion = GameVersionId.Create();
    private static readonly TranslatorId Author = TranslatorId.Create();
    private static readonly TranslatorId Reviewer = TranslatorId.Create();
    private static readonly TranslatorId OtherReviewer = TranslatorId.Create();

    [Theory]
    [InlineData("High Elf")]
    [InlineData(NothingToTranslateEnglish)]
    public void Reject_ARowWithNothingLive_ShouldLoseItsPolishAndBecomeUntranslated(string english)
    {
        // Arrange: a row can hold Polish and an English with nothing to translate, after an import.
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Wysoki elf", Saved);
        translation.ApplySourceChange(Source(english), ChangeVersion, Changed);

        // Act
        Result<TranslationRejection> result = translation.Reject(waiting.Id, Reason("Termin"), Reviewer, SentBack);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TookEffectBefore.ShouldBeFalse();
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
        translation.TranslatedText.ShouldBeNull();
        translation.SubmittedById.ShouldBeNull();
        translation.PreviousSourceText.ShouldBeNull();
        translation.WaitingProposalId.ShouldBeNull();
        translation.WaitingProposal.ShouldBeNull();
        translation.RejectedProposalId.ShouldBe(waiting.Id);
        translation.UpdatedAt.ShouldBe(SentBack);
    }

    [Fact]
    public void Reject_ShouldWriteTheDecisionOnTheProposalAndKeepItsText()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Wysoki elf", Saved);

        // Act
        translation.Reject(waiting.Id, Reason("Ustalony termin to „Elf wysokiego rodu”."), Reviewer, SentBack);

        // Assert
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Rejected);
        waiting.RejectionReason!.Value.ShouldBe("Ustalony termin to „Elf wysokiego rodu”.");
        waiting.DecidedById.ShouldBe(Reviewer);
        waiting.DecidedAt.ShouldBe(SentBack);
        waiting.Text.Value.ShouldBe("Wysoki elf");
        waiting.AuthorId.ShouldBe(Author);
    }

    [Fact]
    public void Reject_ACorrectionOfAnApprovedRow_ShouldKeepTheLiveTextInTheGame()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Elf wysokiego rodu");
        TranslationProposal correction = Propose(translation, "Wysoki elf", Corrected);

        // Act
        Result<TranslationRejection> result = translation.Reject(correction.Id, Reason("Termin"), Reviewer, SentBack);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.Status.ShouldBe(TranslationStatus.Approved);
        translation.TranslatedText.ShouldBe("Elf wysokiego rodu");
        translation.SubmittedById.ShouldBe(Author);
        translation.LiveProposalId.ShouldBe(live.Id);
        translation.WaitingProposalId.ShouldBeNull();
        translation.RejectedProposalId.ShouldBe(correction.Id);
    }

    [Fact]
    public void Reject_ACorrectionOfANeedsReviewRowWithALiveText_ShouldKeepTheStatusAndTheOldEnglish()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Elf wysokiego rodu");
        translation.ApplySourceChange(Source("High Elves"), ChangeVersion, Changed);
        TranslationProposal correction = Propose(translation, "Wysokie elfy", Corrected);

        // Act
        translation.Reject(correction.Id, Reason("Termin"), Reviewer, SentBack);

        // Assert
        translation.Status.ShouldBe(TranslationStatus.NeedsReview);
        translation.TranslatedText.ShouldBe("Elf wysokiego rodu");
        translation.PreviousSourceText.ShouldBe("High Elf");
        translation.RejectedProposalId.ShouldBe(correction.Id);
    }

    [Fact]
    public void Reject_TheCallersOwnWaitingText_ShouldFailAndChangeNothing()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Wysoki elf", Saved);

        // Act
        Result<TranslationRejection> result = translation.Reject(waiting.Id, Reason("Termin"), Author, SentBack);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationProposalEntity.OwnProposal);
        result.Error.Code.ShouldBe("TranslationProposal.OwnProposal");
        result.Error.Type.ShouldBe(TypeOfError.Forbidden);
        waiting.IsWaiting.ShouldBeTrue();
        translation.WaitingProposalId.ShouldBe(waiting.Id);
        translation.Status.ShouldBe(TranslationStatus.Draft);
        translation.UpdatedAt.ShouldBe(Saved);
    }

    [Fact]
    public void Reject_ARepeatOfTheCallersOwnReject_ShouldSucceedAndKeepTheFirstReason()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal sentBack = Propose(translation, "Wysoki elf", Saved);
        translation.Reject(sentBack.Id, Reason("Pierwszy"), Reviewer, SentBack);

        // Act
        Result<TranslationRejection> result = translation.Reject(sentBack.Id, Reason("Drugi"), Reviewer, Later, sentBack);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TookEffectBefore.ShouldBeTrue();
        sentBack.RejectionReason!.Value.ShouldBe("Pierwszy");
        sentBack.DecidedAt.ShouldBe(SentBack);
        translation.UpdatedAt.ShouldBe(SentBack);
    }

    [Fact]
    public void Reject_ARepeatWhileTheCallersOwnNewerTextWaits_ShouldStillSucceed()
    {
        // Arrange: the row's waiting text is the caller's own, but the request does not name it.
        Translation translation = CreateUntranslated();
        TranslationProposal sentBack = Propose(translation, "Wysoki elf", Saved);
        translation.Reject(sentBack.Id, Reason("Termin"), Reviewer, SentBack);
        TranslationProposal newer = Propose(translation, "Elf wysokiego rodu", Later, Reviewer);

        // Act
        Result<TranslationRejection> result = translation.Reject(
            sentBack.Id, Reason("Termin"), Reviewer, Later.AddHours(1), sentBack);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TookEffectBefore.ShouldBeTrue();
        newer.IsWaiting.ShouldBeTrue();
        translation.WaitingProposalId.ShouldBe(newer.Id);
    }

    [Fact]
    public void Reject_ATextSomeoneElseSentBack_ShouldFailAsStale()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal sentBack = Propose(translation, "Wysoki elf", Saved);
        translation.Reject(sentBack.Id, Reason("Pierwszy"), OtherReviewer, SentBack);

        // Act
        Result<TranslationRejection> result = translation.Reject(sentBack.Id, Reason("Drugi"), Reviewer, Later, sentBack);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        sentBack.DecidedById.ShouldBe(OtherReviewer);
    }

    [Fact]
    public void Reject_AReplacedTextWhileTheCallersOwnTextWaits_ShouldFailAsStale()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal replaced = Propose(translation, "Wysoki elf", Saved);
        TranslationProposal own = Propose(translation, "Elf wysokiego rodu", Corrected, Reviewer);

        // Act
        Result<TranslationRejection> result = translation.Reject(replaced.Id, Reason("Termin"), Reviewer, SentBack, replaced);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        own.IsWaiting.ShouldBeTrue();
    }

    [Fact]
    public void Reject_TheCallersOwnTextThatNoLongerWaits_ShouldFailAsStale()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal own = Propose(translation, "Wysoki elf", Saved);
        Propose(translation, "Elf wysokiego rodu", Corrected, OtherReviewer);

        // Act
        Result<TranslationRejection> result = translation.Reject(own.Id, Reason("Termin"), Author, SentBack, own);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Reject_TheLiveText_ShouldFailAsStaleAndKeepIt()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Elf wysokiego rodu");

        // Act
        Result<TranslationRejection> result = translation.Reject(live.Id, Reason("Termin"), Reviewer, SentBack, live);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.LiveProposalId.ShouldBe(live.Id);
        translation.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public void Reject_ATextOfAnotherRow_ShouldFailAsStale()
    {
        // Arrange: the other row's text was even sent back by this caller.
        Translation otherRow = CreateUntranslated();
        TranslationProposal ofOtherRow = Propose(otherRow, "Wysoki elf", Saved);
        otherRow.Reject(ofOtherRow.Id, Reason("Termin"), Reviewer, SentBack);
        Translation translation = CreateUntranslated();
        Propose(translation, "Wysoki elf", Saved);

        // Act
        Result<TranslationRejection> result = translation.Reject(
            ofOtherRow.Id, Reason("Termin"), Reviewer, Later, ofOtherRow);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Reject_ADecidedTextThatIsNotTheNamedOne_ShouldFailAsStale()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal sentBack = Propose(translation, "Wysoki elf", Saved);
        translation.Reject(sentBack.Id, Reason("Termin"), Reviewer, SentBack);

        // Act
        Result<TranslationRejection> result = translation.Reject(
            TranslationProposalId.Create(), Reason("Termin"), Reviewer, Later, sentBack);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
    }

    [Fact]
    public void Reject_OnARemovedRow_ShouldFailBeforeAnyOtherCheck()
    {
        // Arrange: also for the caller's own text and for a repeat.
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Wysoki elf", Saved);
        translation.MarkRemoved(ChangeVersion, Changed);

        // Act
        Result<TranslationRejection> result = translation.Reject(waiting.Id, Reason("Termin"), Author, SentBack);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotRejectRemoved);
        result.Error.Code.ShouldBe("TranslationEntity.CannotRejectRemoved");
        waiting.IsWaiting.ShouldBeTrue();
    }

    [Fact]
    public void Reject_ARepeatOnARowRemovedSince_ShouldFail()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal sentBack = Propose(translation, "Wysoki elf", Saved);
        translation.Reject(sentBack.Id, Reason("Termin"), Reviewer, SentBack);
        translation.MarkRemoved(ChangeVersion, Later);

        // Act
        Result<TranslationRejection> result = translation.Reject(
            sentBack.Id, Reason("Termin"), Reviewer, Later.AddHours(1), sentBack);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.CannotRejectRemoved);
    }

    [Fact]
    public void Reject_WhenAnotherWriteDecidedTheTextAfterTheRowWasRead_ShouldFailAsChangedMeanwhile()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Wysoki elf", Saved);
        typeof(TranslationProposal).GetProperty(nameof(TranslationProposal.Outcome))!
            .SetValue(waiting, TranslationProposalOutcome.Approved);

        // Act
        Result<TranslationRejection> result = translation.Reject(waiting.Id, Reason("Termin"), Reviewer, SentBack);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.ChangedMeanwhile);
    }

    [Fact]
    public void Reject_WithAClockBehindTheRow_ShouldGiveTheDecisionTheRowsNewLastChange()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Wysoki elf", Saved);

        // Act
        translation.Reject(waiting.Id, Reason("Termin"), Reviewer, Saved.AddHours(-1));

        // Assert
        translation.UpdatedAt.ShouldBeGreaterThan(Saved);
        waiting.DecidedAt.ShouldBe(translation.UpdatedAt);
    }

    [Fact]
    public void Propose_AfterASendBack_ShouldWaitAndEndTheLabel()
    {
        // Arrange
        Translation translation = CreateSentBack();

        // Act: the same text may come back too, and a reviewer sees it again.
        TranslationProposal corrected = Propose(translation, "Wysoki elf", Later);

        // Assert
        translation.RejectedProposalId.ShouldBeNull();
        translation.WaitingProposalId.ShouldBe(corrected.Id);
        translation.Status.ShouldBe(TranslationStatus.Draft);
        translation.TranslatedText.ShouldBe("Wysoki elf");
    }

    [Fact]
    public void Approve_TheLiveTextAgainAfterASendBack_ShouldEndTheLabel()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal live = ApproveNew(translation, "Elf wysokiego rodu");
        translation.ApplySourceChange(Source("High Elves"), ChangeVersion, Changed);
        TranslationProposal correction = Propose(translation, "Wysokie elfy", Corrected);
        translation.Reject(correction.Id, Reason("Termin"), Reviewer, SentBack);

        // Act
        Result<TranslationApproval> result = translation.Approve(live.Id, SentBack, Reviewer, Later);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        translation.RejectedProposalId.ShouldBeNull();
        translation.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public void Approve_ATextThatWasSentBack_ShouldFailAsStaleAlsoAsARestore()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        ApproveNew(translation, "Elf wysokiego rodu");
        TranslationProposal sentBack = Propose(translation, "Wysoki elf", Corrected);
        translation.Reject(sentBack.Id, Reason("Termin"), Reviewer, SentBack);

        // Act
        Result<TranslationApproval> result = translation.Approve(sentBack.Id, SentBack, Reviewer, Later, sentBack);

        // Assert
        result.Error.ShouldBe(DomainErrors.TranslationEntity.StaleProposal);
        translation.TranslatedText.ShouldBe("Elf wysokiego rodu");
        sentBack.Outcome.ShouldBe(TranslationProposalOutcome.Rejected);
    }

    [Theory]
    [InlineData("High Elves", TranslationStatus.Untranslated, true)]
    [InlineData(NothingToTranslateEnglish, TranslationStatus.NothingToTranslate, false)]
    public void ApplySourceChange_AfterASendBack_ShouldEndTheLabelOnlyWhenNothingIsLeftToTranslate(
        string newEnglish, TranslationStatus expectedStatus, bool keepsTheLabel)
    {
        // Arrange
        Translation translation = CreateSentBack();

        // Act
        translation.ApplySourceChange(Source(newEnglish), ChangeVersion, Later);

        // Assert
        translation.Status.ShouldBe(expectedStatus);
        (translation.RejectedProposalId is not null).ShouldBe(keepsTheLabel);
    }

    [Fact]
    public void Restore_ARowRemovedAfterASendBack_ShouldStillShowTheSendBack()
    {
        // Arrange
        Translation translation = CreateSentBack();
        TranslationProposalId? sentBackId = translation.RejectedProposalId;
        translation.MarkRemoved(ChangeVersion, Later);

        // Act
        translation.Restore(Later.AddDays(1));

        // Assert
        translation.RejectedProposalId.ShouldBe(sentBackId);
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
    }

    [Fact]
    public void ApplyNothingToTranslateRule_OnASentBackRow_ShouldLeaveItToItsAuthor()
    {
        // Arrange
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Kropki", Saved);
        translation.ApplySourceChange(Source(NothingToTranslateEnglish), ChangeVersion, Changed);
        translation.Reject(waiting.Id, Reason("To zostaje bez zmian."), Reviewer, SentBack);

        // Act
        bool changed = translation.ApplyNothingToTranslateRule(Later);

        // Assert
        changed.ShouldBeFalse();
        translation.Status.ShouldBe(TranslationStatus.Untranslated);
        translation.UpdatedAt.ShouldBe(SentBack);
    }

    private static TranslationRejectionReason Reason(string text) => TranslationRejectionReason.Create(text).Value;

    private static TranslationSource Source(string text) => TranslationSource.Create(text, null, null).Value;

    private static Translation CreateUntranslated() =>
        Translation.Create(FragmentKey.Create(620756992, 1001).Value, Source("High Elf"), IntroducedVersion, Created).Value;

    private static Translation CreateSentBack()
    {
        Translation translation = CreateUntranslated();
        TranslationProposal waiting = Propose(translation, "Wysoki elf", Saved);
        Result<TranslationRejection> rejection = translation.Reject(waiting.Id, Reason("Termin"), Reviewer, SentBack);

        return rejection.IsSuccess
            ? translation
            : throw new InvalidOperationException($"The arrange step could not send back: {rejection.Error.Code}.");
    }

    private static TranslationProposal Propose(
        Translation translation, string text, DateTimeOffset at, TranslatorId? author = null) =>
        translation.Propose(text, author ?? Author, TranslationProposalOrigin.Save, null, at).Value;

    private static TranslationProposal ApproveNew(Translation translation, string text)
    {
        TranslationProposal proposal = Propose(translation, text, Saved);
        Result<TranslationApproval> approval = translation.Approve(proposal.Id, Saved, Reviewer, Approved);

        return approval.IsSuccess
            ? proposal
            : throw new InvalidOperationException($"The arrange step could not approve: {approval.Error.Code}.");
    }
}

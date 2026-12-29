using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.SaveBudget;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Net.Http.Headers;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Translations;

public sealed class FillIdenticalTranslationsHandlerTests
{
    private const int FileId = 620756997;
    private const string Source = "Wooden Spear[E]";
    private const string Polish = "Drewniana włócznia";
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FillTime = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
    private static readonly GameVersionId VersionId = GameVersionId.Create();
    private static readonly TranslatorId CurrentTranslator = TranslatorId.Create();
    private static readonly TranslatorId OtherTranslator = TranslatorId.Create();

    private readonly ITranslationRepository _translationRepository = Substitute.For<ITranslationRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly List<TranslationReadModel> _readModels = [];
    private readonly List<TranslationProposalReadModel> _proposalReadModels = [];
    private readonly InMemorySaveLedger _saveLedger = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly List<string> _callOrder = [];

    private StubTranslatorProvisioner _provisioner = new(Result.Success(CurrentTranslator));
    private TranslationSaveBudgetSettings _budgetSettings = new();
    private bool _callerIsAdmin;

    /// <summary>A database error, and what the execution strategy throws when the database stays down.</summary>
    public static TheoryData<Exception> HandBackFailures => new()
    {
        new NpgsqlException("database down"),
        new RetryLimitExceededException("still down after the retries", new NpgsqlException("database down"))
    };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u0007")]
    [InlineData("\u2028")]
    public async Task Handle_WhenTheTextIsBlank_ShouldReturnAValidationErrorAndSpendNothing(string? typedText)
    {
        // Arrange: JSON can send null in a property the contract calls non-nullable.
        Translation row = Row(1);
        GivenRows(row, Row(2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, typedText!);

        // Assert
        result.Error.Code.ShouldBe("Translations.Validation");
        _saveLedger.RecordCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WithTheEmptyId_ShouldReturnAValidationErrorAndLoadNothing()
    {
        // Arrange: the all-zero id never points at a row, so it is refused as a value, as approve does.
        Translation row = Row(1);
        GivenRows(row, Row(2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await CreateHandler().Handle(
            new FillIdenticalTranslations.Command(TranslationId.Empty, Polish, SeenTextTags.Of(null)), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("Translations.Validation");
        await _translationRepository.DidNotReceive().GetByIdAsync(Arg.Any<TranslationId>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Stara włócznia")]
    public async Task Handle_WithANewTextOnARowThatWasNotApproved_ShouldMakeItTheWaitingProposal(string? storedPolish)
    {
        // Arrange
        Translation row = Row(1, polish: storedPolish);
        GivenRows(row, Row(2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.TranslationSaved.ShouldBeTrue();
        TranslationProposal waiting = row.WaitingProposal.ShouldNotBeNull();
        waiting.Text.Value.ShouldBe(Polish);
        waiting.Origin.ShouldBe(TranslationProposalOrigin.Save);
    }

    [Fact]
    public async Task Handle_WhenTheTextHoldsCharactersTheGameDoesNotUse_ShouldStoreItWithoutThemInEveryRow()
    {
        // Arrange
        Translation row = Row(1);
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, "Drewniana\u2028włócz\u0007nia");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.TranslatedText.ShouldBe(Polish);
        twin.TranslatedText.ShouldBe(Polish);
    }

    [Fact]
    public async Task Handle_WhenTheRowIsUnknown_ShouldReturnNotFound()
    {
        // Arrange
        _translationRepository.GetByIdAsync(Arg.Any<TranslationId>(), Arg.Any<CancellationToken>())
            .Returns(Maybe<Translation>.None);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await CreateHandler().Handle(
            new FillIdenticalTranslations.Command(TranslationId.Create(), Polish, SeenTextTags.Of(null)), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.NotFound");
    }

    [Fact]
    public async Task Handle_WhenTheRowIsRemoved_ShouldRefuseAndSpendNothing()
    {
        // Arrange
        Translation row = Row(1);
        row.MarkRemoved(VersionId, Now);
        GivenRows(row, Row(2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.CannotEditRemoved");
        _saveLedger.RecordCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenThePlaceholderCountDiffersFromTheEnglish_ShouldRefuseBeforeAnyPermit()
    {
        // Arrange
        Translation row = Row(1, source: "Talk to <--DO_NOT_TOUCH!-->");
        Translation twin = Row(2, source: "Talk to <--DO_NOT_TOUCH!-->");
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, "Porozmawiaj");

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        _saveLedger.RecordCalls.ShouldBe(0);
        twin.TranslatedText.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_WhenRemovingACharacterMakesAPlaceholder_ShouldCountItAndRefuse()
    {
        // Arrange
        Translation row = Row(1);
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, "Włócznia <--DO_NOT_\u0007TOUCH!-->");

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        _saveLedger.RecordCalls.ShouldBe(0);
        twin.TranslatedText.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_OnAnUntranslatedRowWithTwins_ShouldWriteEveryRowAsADraftOfTheCaller()
    {
        // Arrange
        Translation row = Row(1);
        Translation[] twins = [Row(2), Row(3)];
        GivenRows(row, twins);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(2);
        result.Value.TranslationSaved.ShouldBeTrue();
        new[] { row }.Concat(twins).ShouldAllBe(translation => translation.TranslatedText == Polish
            && translation.Status == TranslationStatus.Draft
            && translation.SubmittedById == CurrentTranslator);
        await _unitOfWork.Received(1).SaveChangesInTransactionAsync(
            Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WithTwins_ShouldWriteEachCopyAsAWaitingProposalLinkedToThisRowsNewProposal()
    {
        // Arrange: each copy waits for approval like a normal save (owner decision of 2026-11-27 on #378).
        Translation row = Row(1);
        Translation[] twins = [Row(2), Row(3)];
        GivenRows(row, twins);

        // Act
        await Fill(row, Polish);

        // Assert
        TranslationProposal saved = row.WaitingProposal.ShouldNotBeNull();
        foreach (Translation twin in twins)
        {
            TranslationProposal copy = twin.WaitingProposal.ShouldNotBeNull();
            copy.Origin.ShouldBe(TranslationProposalOrigin.IdenticalTextCopy);
            copy.CopiedFromProposalId.ShouldBe(saved.Id);
            copy.AuthorId.ShouldBe(CurrentTranslator);
            copy.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        }
    }

    [Fact]
    public async Task Handle_WithTheTextTheWaitingProposalShows_ShouldWriteOnlyTheCopiesAndLinkThemToIt()
    {
        // Arrange: the form shows the waiting text, not the live one, so pressing the button without an edit
        // adds no second proposal and spends no overwrite (spec 0014, spec 0019).
        Translation row = Row(1, polish: "Stara włócznia", approve: true);
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, Polish, CurrentTranslator, Now.AddHours(2));
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.TranslationSaved.ShouldBeFalse();
        result.Value.FilledCount.ShouldBe(1);
        row.WaitingProposalId.ShouldBe(waiting.Id);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
        twin.WaitingProposal.ShouldNotBeNull().CopiedFromProposalId.ShouldBe(waiting.Id);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(1, 0));
    }

    [Fact]
    public async Task Handle_WhenTheDomainFindsTheWaitingProposalAlreadyDecided_ShouldRefuseAndHandEveryPermitBack()
    {
        // Arrange: the domain's defensive check (ADR-0078 §6). The permits are taken before the save checks
        // the waiting proposal, so a refusal there hands them back.
        Translation row = Row(1);
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, "Stara włócznia", CurrentTranslator, Now);
        typeof(TranslationProposal).GetProperty(nameof(TranslationProposal.Outcome))!
            .SetValue(waiting, TranslationProposalOutcome.Replaced);
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.ChangedMeanwhile");
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(0, 0));
        twin.TranslatedText.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_WhenTheDomainFindsATwinsProposalAlreadyDecided_ShouldRefuseAndHandEveryPermitBack()
    {
        // Arrange: the same defensive check on a draft the fill replaces.
        Translation row = Row(1);
        Translation twin = Row(2, polish: "Stara włócznia", author: OtherTranslator);
        typeof(TranslationProposal).GetProperty(nameof(TranslationProposal.Outcome))!
            .SetValue(twin.WaitingProposal, TranslationProposalOutcome.Approved);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.ChangedMeanwhile");
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(0, 0));
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(
            Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WithADraftOfSomeoneElseAmongTheTwins_ShouldReplaceItAndKeepItInTheHistory()
    {
        // Arrange (owner decision 1 of 2026-12-05 on #1648: a draft by any author).
        Translation row = Row(1);
        Translation twin = Row(2, polish: "Stara włócznia", author: OtherTranslator);
        TranslationProposal replaced = twin.WaitingProposal.ShouldNotBeNull();
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(1);
        replaced.Outcome.ShouldBe(TranslationProposalOutcome.Replaced);
        replaced.AuthorId.ShouldBe(OtherTranslator);
        TranslationProposal copy = twin.WaitingProposal.ShouldNotBeNull();
        copy.Id.ShouldNotBe(replaced.Id);
        copy.Origin.ShouldBe(TranslationProposalOrigin.IdenticalTextCopy);
        copy.CopiedFromProposalId.ShouldBe(row.WaitingProposalId);
        copy.AuthorId.ShouldBe(CurrentTranslator);
        twin.Status.ShouldBe(TranslationStatus.Draft);
        twin.TranslatedText.ShouldBe(Polish);
        twin.SubmittedById.ShouldBe(CurrentTranslator);
    }

    [Theory]
    [InlineData("Nowa włócznia", "Nowa włócznia", 5, 3)]
    [InlineData("Stara włócznia", "Stara włócznia", 4, 2)]
    [InlineData("Stara włócznia\n", "Stara włócznia", 4, 2)]
    [InlineData("Stara\u0007 włócznia", "Stara włócznia", 4, 2)]
    public async Task Handle_AsAPlainTranslator_ShouldTakeOnePermitPerSavedRowAndOneOverwritePerReplacedPolish(
        string typedText,
        string storedText,
        int expectedSaves,
        int expectedOverwrites)
    {
        // Arrange: two empty rows, two drafts, and this row's own Polish, which only a new text replaces.
        Translation row = Row(1, polish: "Stara włócznia");
        GivenRowsForText(
            storedText, row, Row(2), Row(3, polish: "Inna włócznia"), Row(4), Row(5, polish: "Cudza włócznia", author: OtherTranslator));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, typedText);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(expectedSaves, expectedOverwrites));
        _saveLedger.RecordCalls.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_WithTheTextAnApprovedRowAlreadyHas_ShouldKeepTheRowAndLinkTheCopiesToTheLiveText()
    {
        // Arrange
        Translation row = Row(1, polish: Polish, approve: true);
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.TranslationSaved.ShouldBeFalse();
        result.Value.FilledCount.ShouldBe(1);
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.WaitingProposalId.ShouldBeNull();
        twin.WaitingProposal.ShouldNotBeNull().CopiedFromProposalId.ShouldBe(row.LiveProposalId);
        OverwriteEntries().ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WithANewTextOnAnApprovedRow_ShouldKeepTheLiveTextAndLogTheOverwrite()
    {
        // Arrange: a fill never changes the game file (spec 0014), so nothing is rebuilt.
        Translation row = Row(1, polish: "Stara włócznia", approve: true);
        GivenRows(row, Row(2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.TranslatedText.ShouldBe("Stara włócznia");
        row.WaitingProposal.ShouldNotBeNull().Text.Value.ShouldBe(Polish);
        OverwriteEntries().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_WithDraftsAmongTheTwins_ShouldLogOneOverwritePerReplacedRowAndNoneForAnEmptyOne()
    {
        // Arrange: this row, two drafts and one empty row. Every overwrite counts in the owner's alert
        // (ADR-0072 §6).
        Translation row = Row(1, polish: "Stara włócznia", approve: true);
        GivenRows(row, Row(2, polish: "Inna włócznia"), Row(3), Row(4, polish: "Cudza włócznia", author: OtherTranslator));

        // Act
        await Fill(row, Polish);

        // Assert
        List<CapturingLoggerFactory.LogEntry> overwrites = OverwriteEntries();
        overwrites.ShouldAllBe(entry => entry.Level == LogLevel.Information);
        overwrites.Select(entry => entry.Message).ShouldBe(
        [
            OverwriteLine(gossipId: 1, TranslationStatus.Approved),
            OverwriteLine(gossipId: 2, TranslationStatus.Draft),
            OverwriteLine(gossipId: 4, TranslationStatus.Draft)
        ]);
    }

    [Fact]
    public async Task Handle_OnAnUntranslatedRow_ShouldLogNoOverwrite()
    {
        // Arrange
        Translation row = Row(1);
        GivenRows(row, Row(2));

        // Act
        await Fill(row, Polish);

        // Assert
        OverwriteEntries().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Polish)]
    [InlineData(Polish + "\u0007")]
    public async Task Handle_WithAnUnchangedTextAndNoRowToFill_ShouldWriteNothingAndTakeNoPermit(string typedText)
    {
        // Arrange: "unchanged" compares the text as the save stores it.
        Translation row = Row(1, polish: Polish);
        GivenRows(row);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, typedText);

        // Assert
        result.Value.FilledCount.ShouldBe(0);
        result.Value.TranslationSaved.ShouldBeFalse();
        _saveLedger.RecordCalls.ShouldBe(0);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(
            Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        FilledEntries().ShouldBeEmpty();
        // A first attempt that committed and then failed before its signal looks like this.
        _callOrder.ShouldBe([nameof(IPublicProgressRefreshScheduler.ScheduleRefresh)]);
    }

    [Fact]
    public async Task Handle_WhenTheCopyDoesNotFit_ShouldAnswerWithTheSaveCodeAndChangeNoRow()
    {
        // Arrange: two saves left, three needed.
        _budgetSettings = SmallBudget(saveLimit: 3);
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 0);
        Translation row = Row(1);
        Translation[] twins = [Row(2), Row(3)];
        GivenRows(row, twins);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("Translations.SaveBudgetExhausted");
        result.Error.Message.ShouldContain("3 rows");
        _saveLedger.RecordCalls.ShouldBe(0);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(1, 0));
        new[] { row }.Concat(twins).ShouldAllBe(translation => translation.TranslatedText == null);
    }

    [Fact]
    public async Task Handle_WhenTheCopyCannotFit_ShouldRefuseBeforeLoadingARowOrWritingAPermit()
    {
        // Arrange: a refused fill must stay cheap however large its group, because it can be sent again
        // and again (ADR-0072 amendment of 2026-11-27).
        _budgetSettings = SmallBudget(saveLimit: 3);
        Translation row = Row(1);
        GivenRows(row, Row(2), Row(3), Row(4));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("Translations.SaveBudgetExhausted");
        result.Error.Message.ShouldContain("4 rows");
        _saveLedger.RecordCalls.ShouldBe(0);
        await _translationRepository.DidNotReceive().GetRowsToFillAsync(
            Arg.Any<TranslationSource>(), Arg.Any<TranslationId>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTheDraftsDoNotFitTheOverwriteLimit_ShouldRefuseBeforeLoadingARowAndLogThatBudget()
    {
        // Arrange: the text is this row's already, so only the three drafts are overwrites. Two of four
        // permits are used, and the save limit has room for all four rows.
        _budgetSettings = OverwriteBudget(overwriteLimit: 4);
        _saveLedger.Seed(CurrentTranslator, saves: 7, overwrites: 2);
        Translation row = Row(1, polish: Polish);
        Translation[] twins =
            [Row(2), Row(3, polish: "Inna włócznia"), Row(4, polish: "Inna włócznia"), Row(5, polish: "Inna włócznia")];
        GivenRows(row, twins);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("Translations.OverwriteBudgetExhausted");
        result.Error.Message.ShouldContain("more than the 4 times this account may in 24 hours");
        _saveLedger.RecordCalls.ShouldBe(0);
        await _translationRepository.DidNotReceive().GetRowsToFillAsync(
            Arg.Any<TranslationSource>(), Arg.Any<TranslationId>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        twins[0].TranslatedText.ShouldBeNull();
        BudgetEntries().ShouldBeEmpty();
        FillRefusedEntries().ShouldHaveSingleItem().Message.ShouldContain(
            "needs 3 permits, 2 used in the last 24 h, budget Overwrites, limit 4");
    }

    [Fact]
    public async Task Handle_WhenTheDraftsFitTheOverwriteLimitExactly_ShouldFillEveryRow()
    {
        // Arrange
        _budgetSettings = OverwriteBudget(overwriteLimit: 4);
        _saveLedger.Seed(CurrentTranslator, saves: 2, overwrites: 2);
        Translation row = Row(1, polish: Polish);
        GivenRows(row, Row(2), Row(3, polish: "Inna włócznia"), Row(4, polish: "Inna włócznia"));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(3);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(5, 4));
    }

    [Fact]
    public async Task Handle_WhenTheOverwriteLimitIsAlreadyExceeded_ShouldStillFillEmptyRows()
    {
        // Arrange: the limit was lowered below the overwrites of the last 24 hours. A copy into empty rows
        // replaces no Polish, so only the save budget counts for it.
        _budgetSettings = OverwriteBudget(overwriteLimit: 1);
        _saveLedger.Seed(CurrentTranslator, saves: 2, overwrites: 2);
        Translation row = Row(1);
        GivenRows(row, Row(2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(4, 2));
    }

    [Fact]
    public async Task Handle_WhenTheCopyCannotFit_ShouldLogAnInformationLineAndNoBudgetWarning()
    {
        // Arrange: nothing was spent, and a group larger than the limit is the normal result of pressing the
        // offered button, so the owner's alert must not count it (#977).
        _budgetSettings = SmallBudget(saveLimit: 3);
        Translation row = Row(1);
        GivenRows(row, Row(2), Row(3), Row(4));

        // Act
        await Fill(row, Polish);

        // Assert
        BudgetEntries().ShouldBeEmpty();
        CapturingLoggerFactory.LogEntry refused = FillRefusedEntries().ShouldHaveSingleItem();
        refused.Level.ShouldBe(LogLevel.Information);
        refused.Message.ShouldContain("needs 4 permits, 0 used in the last 24 h, budget Saves, limit 3");
        refused.Message.ShouldNotStartWith(TranslationSaveBudgetLogText.BudgetPrefix);
    }

    [Fact]
    public async Task Handle_WhenParallelSavesUseTheRoomAfterTheCheck_ShouldStillRefuseAndHandEveryPermitBack()
    {
        // Arrange: the early check sees room for three; two parallel saves take it before the permits land.
        _budgetSettings = SmallBudget(saveLimit: 3);
        _saveLedger.ParallelSavesBeforeRecord = 2;
        Translation row = Row(1);
        Translation[] twins = [Row(2), Row(3)];
        GivenRows(row, twins);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert: the permits were spent for a moment, so this refusal is the budget Warning (ADR-0072 §6).
        result.Error.Code.ShouldBe("Translations.SaveBudgetExhausted");
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(2, 0));
        twins.ShouldAllBe(translation => translation.TranslatedText == null);
        BudgetEntries().Count.ShouldBe(1);
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenATwinIsApprovedBetweenTheCountAndTheLoad_ShouldFillAndCountOnlyTheLoadedRows()
    {
        // Arrange: the count saw three rows to fill; by the load, two had been approved by someone else.
        Translation row = Row(1);
        Translation twin = Row(2);
        GivenRows(row, twin);
        _translationRepository.CountRowsToFillAsync(row.Source, row.Id, Polish, Arg.Any<CancellationToken>())
            .Returns(new RowsToFillCount(3, 2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(1);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(2, 0));
        FilledEntries().ShouldHaveSingleItem().Message.ShouldContain("into 1 rows");
    }

    [Fact]
    public async Task Handle_WhenATwinGetsADraftBetweenTheCountAndTheLoad_ShouldTakeItsOverwritePermit()
    {
        // Arrange: the count saw an empty twin; by the load, someone had saved a draft there.
        Translation row = Row(1);
        GivenRows(row, Row(2, polish: "Cudza włócznia", author: OtherTranslator));
        _translationRepository.CountRowsToFillAsync(row.Source, row.Id, Polish, Arg.Any<CancellationToken>())
            .Returns(new RowsToFillCount(1, 0));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(1);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(2, 1));
    }

    [Fact]
    public async Task Handle_WhenMoreDraftsAreLoadedThanFitTheOverwriteLimit_ShouldRefuseAndHandEveryPermitBack()
    {
        // Arrange: the early check saw one draft, which fits; the load finds three.
        _budgetSettings = OverwriteBudget(overwriteLimit: 2);
        Translation row = Row(1);
        Translation[] twins =
            [Row(2, polish: "Inna włócznia"), Row(3, polish: "Inna włócznia"), Row(4, polish: "Inna włócznia")];
        GivenRows(row, twins);
        _translationRepository.CountRowsToFillAsync(row.Source, row.Id, Polish, Arg.Any<CancellationToken>())
            .Returns(new RowsToFillCount(1, 1));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("Translations.OverwriteBudgetExhausted");
        _saveLedger.RecordCalls.ShouldBe(1);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(0, 0));
        twins.ShouldAllBe(translation => translation.TranslatedText == "Inna włócznia");
    }

    [Fact]
    public async Task Handle_WhenEveryTwinIsApprovedBetweenTheCountAndTheLoadAndTheTextIsStored_ShouldWriteNothing()
    {
        // Arrange
        Translation row = Row(1, polish: Polish);
        GivenRows(row);
        _translationRepository.CountRowsToFillAsync(row.Source, row.Id, Polish, Arg.Any<CancellationToken>())
            .Returns(new RowsToFillCount(2, 0));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(0);
        result.Value.TranslationSaved.ShouldBeFalse();
        _saveLedger.RecordCalls.ShouldBe(0);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(
            Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenARowToFillAppearsAfterACountThatLeftNothingToSave_ShouldWriteNothing()
    {
        // Arrange: this row has the text already and the count found no row to fill, so no room was checked.
        // A row that appears after that count waits for the next press.
        Translation row = Row(1, polish: Polish);
        Translation twin = Row(2);
        GivenRows(row, twin);
        _translationRepository.CountRowsToFillAsync(row.Source, row.Id, Polish, Arg.Any<CancellationToken>())
            .Returns(new RowsToFillCount(0, 0));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(0);
        _saveLedger.RecordCalls.ShouldBe(0);
        twin.TranslatedText.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_WhenMoreRowsAreLoadedThanCounted_ShouldLetThePermitsDecide()
    {
        // Arrange: the early check saw room for two saves; the load finds four, which do not fit.
        _budgetSettings = SmallBudget(saveLimit: 3);
        Translation row = Row(1);
        Translation[] twins = [Row(2), Row(3), Row(4)];
        GivenRows(row, twins);
        _translationRepository.CountRowsToFillAsync(row.Source, row.Id, Polish, Arg.Any<CancellationToken>())
            .Returns(new RowsToFillCount(1, 0));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("Translations.SaveBudgetExhausted");
        _saveLedger.RecordCalls.ShouldBe(1);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(0, 0));
        twins.ShouldAllBe(translation => translation.TranslatedText == null);
    }

    [Fact]
    public async Task Handle_WhenTheCallerIsAnAdmin_ShouldNeitherSpendNorBeRefusedButLogEveryOverwrite()
    {
        // Arrange: the alert across accounts counts the overwrites of a caller with no budget too (ADR-0072 §6).
        _callerIsAdmin = true;
        _budgetSettings = SmallBudget(saveLimit: 1);
        Translation row = Row(1);
        GivenRows(row, Row(2), Row(3, polish: "Inna włócznia"), Row(4, polish: "Inna włócznia"));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Value.FilledCount.ShouldBe(3);
        _saveLedger.RecordCalls.ShouldBe(0);
        OverwriteEntries().Count.ShouldBe(2);
        BudgetEntries().ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheWriteFails_ShouldHandEveryPermitBackAndRethrow()
    {
        // Arrange: a 409 on one row changes no row, so the action spent nothing (ADR-0072 amendment). A draft
        // that was not replaced must not count toward the overwrite alert (§6).
        Translation row = Row(1);
        GivenRows(row, Row(2), Row(3, polish: "Inna włócznia"));
        _unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DbUpdateConcurrencyException("a parallel save"));

        // Act
        await Should.ThrowAsync<DbUpdateConcurrencyException>(async () => await Fill(row, Polish));

        // Assert
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(0, 0));
        OverwriteEntries().ShouldBeEmpty();
        FilledEntries().ShouldBeEmpty();
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenThePermitStepFailsAfterItsInsert_ShouldHandEveryPermitBackAndRethrow()
    {
        // Arrange: the permits are stored, then the count breaks; nothing was written to the rows.
        Translation row = Row(1);
        Translation[] twins = [Row(2), Row(3)];
        GivenRows(row, twins);
        _saveLedger.RecordFailure = new NpgsqlException("the count broke");

        // Act
        await Should.ThrowAsync<NpgsqlException>(async () => await Fill(row, Polish));

        // Assert
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(0, 0));
        twins.ShouldAllBe(translation => translation.TranslatedText == null);
    }

    [Fact]
    public async Task Handle_WhenOnlyTheOverwriteBudgetIsSpent_ShouldRefuseAFillThatReplacesThisRowsPolish()
    {
        // Arrange: this row has Polish, so its own save is the fill's one overwrite.
        _budgetSettings = OverwriteBudget(overwriteLimit: 1);
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 1);
        Translation row = Row(1, polish: "Stara włócznia");
        Translation[] twins = [Row(2), Row(3)];
        GivenRows(row, twins);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert: the early check counts this row's overwrite too, so nothing is recorded.
        result.Error.Code.ShouldBe("Translations.OverwriteBudgetExhausted");
        _saveLedger.RecordCalls.ShouldBe(0);
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(1, 1));
        twins.ShouldAllBe(translation => translation.TranslatedText == null);
        row.TranslatedText.ShouldBe("Stara włócznia");
    }

    [Fact]
    public async Task Handle_WhenProvisioningFails_ShouldReturnItsErrorAndSpendNothing()
    {
        // Arrange: a token without a usable subject must never be attributed.
        Translation row = Row(1);
        Translation[] twins = [Row(2)];
        GivenRows(row, twins);
        _provisioner = new StubTranslatorProvisioner(Result.Failure<TranslatorId>(new Error(
            "Translators.Unauthenticated", "no subject", TypeOfError.Forbidden)));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish);

        // Assert
        result.Error.Code.ShouldBe("Translators.Unauthenticated");
        _saveLedger.RecordCalls.ShouldBe(0);
        twins.ShouldAllBe(translation => translation.TranslatedText == null);
    }

    [Theory]
    [MemberData(nameof(HandBackFailures))]
    public async Task Handle_WhenTheHandBackFailsToo_ShouldLogAWarningAndRethrowTheWritesError(Exception handBackFailure)
    {
        // Arrange
        Translation row = Row(1);
        GivenRows(row, Row(2));
        _unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DbUpdateConcurrencyException("a parallel save"));
        _saveLedger.RemoveFailure = handBackFailure;

        // Act
        await Should.ThrowAsync<DbUpdateConcurrencyException>(async () => await Fill(row, Polish));

        // Assert
        List<CapturingLoggerFactory.LogEntry> warnings = _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.TranslationSavePermitsNotHandedBack)
            .ToList();
        warnings.Count.ShouldBe(1);
        warnings[0].Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task Handle_WhenTheWriteOfAnAdminFails_ShouldHandNothingBackAndLogNoWarning()
    {
        // Arrange: a caller with no budget took no permit, so there is nothing to give back.
        _callerIsAdmin = true;
        Translation row = Row(1);
        GivenRows(row, Row(2));
        _unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new DbUpdateConcurrencyException("a parallel save"));
        _saveLedger.RemoveFailure = new NpgsqlException("database down");

        // Act
        await Should.ThrowAsync<DbUpdateConcurrencyException>(async () => await Fill(row, Polish));

        // Assert
        _loggerFactory.Entries.ShouldNotContain(entry => entry.EventId.Id == EventIds.TranslationSavePermitsNotHandedBack);
    }

    [Fact]
    public async Task Handle_WhenTheClientLeavesAfterThePermitsAreTaken_ShouldStillFillEveryRow()
    {
        // Arrange: nothing from the permits to the commit listens to the request's token.
        Translation row = Row(1);
        Translation[] twins = [Row(2), Row(3)];
        GivenRows(row, twins);
        using CancellationTokenSource clientLeaves = new();
        _saveLedger.CancelAfterRecord = clientLeaves;

        // Act: only the read of the answer after the commit follows the token.
        await Should.ThrowAsync<OperationCanceledException>(CreateHandler().Handle(
            new FillIdenticalTranslations.Command(row.Id, Polish, SeenTextTags.Of(null)), clientLeaves.Token).AsTask());

        // Assert
        await _unitOfWork.Received(1).SaveChangesInTransactionAsync(
            Arg.Any<Func<CancellationToken, Task<bool>>>(), CancellationToken.None);
        twins.ShouldAllBe(translation => translation.TranslatedText == Polish);
        _callOrder.ShouldBe([nameof(IPublicProgressRefreshScheduler.ScheduleRefresh)]);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(null, 0)]
    [InlineData(Polish, 1)]
    public async Task Handle_WhenRowsAreFilled_ShouldScheduleOneCountOfTheHomePageNumbersAfterTheCommit(
        string? storedPolish, int emptyTwins)
    {
        // Arrange: this row and its twins, this row alone, or the twins alone after a save of the same text.
        Translation row = Row(1, polish: storedPolish);
        GivenRows(row, [.. Enumerable.Range(2, emptyTwins).Select(gossipId => Row(gossipId))]);
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add(nameof(IUnitOfWork.SaveChangesInTransactionAsync)));

        // Act
        await Fill(row, Polish);

        // Assert
        _callOrder.ShouldBe([
            nameof(IUnitOfWork.SaveChangesInTransactionAsync), nameof(IPublicProgressRefreshScheduler.ScheduleRefresh)]);
    }

    [Fact]
    public async Task Handle_AtTheAlertThreshold_ShouldLogOneWarningForTheWholeFill()
    {
        // Arrange
        _budgetSettings = new TranslationSaveBudgetSettings
        {
            SaveLimit = 100,
            SaveAlertThreshold = 3,
            OverwriteLimit = 50,
            OverwriteAlertThreshold = 50
        };
        Translation row = Row(1);
        GivenRows(row, Row(2), Row(3), Row(4));

        // Act
        await Fill(row, Polish);

        // Assert
        BudgetEntries().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_FarAboveBothAlertThresholds_ShouldLogOneWarningPerBudgetForTheWholeFill()
    {
        // Arrange: one press jumps over both thresholds by several rows.
        _budgetSettings = new TranslationSaveBudgetSettings
        {
            SaveLimit = 100,
            SaveAlertThreshold = 3,
            OverwriteLimit = 50,
            OverwriteAlertThreshold = 2
        };
        Translation row = Row(1);
        GivenRows(
            row, Row(2), Row(3), Row(4, polish: "Inna włócznia"), Row(5, polish: "Inna włócznia"), Row(6, polish: "Inna włócznia"));

        // Act
        await Fill(row, Polish);

        // Assert
        List<CapturingLoggerFactory.LogEntry> warnings = BudgetEntries();
        warnings.Count.ShouldBe(2);
        warnings[0].Message.ShouldContain("budget Saves, outcome AlertThreshold, 6 with this save");
        warnings[1].Message.ShouldContain("budget Overwrites, outcome AlertThreshold, 3 with this save");
    }

    [Fact]
    public async Task Handle_ShouldLogOneInformationLineWithTheRowAndTheFilledCount()
    {
        // Arrange
        Translation row = Row(1);
        GivenRows(row, Row(2), Row(3, polish: "Inna włócznia"), Row(4));

        // Act
        await Fill(row, Polish);

        // Assert
        List<CapturingLoggerFactory.LogEntry> filled = FilledEntries();
        filled.Count.ShouldBe(1);
        filled[0].Level.ShouldBe(LogLevel.Information);
        filled[0].Message.ShouldContain(
            $"({FileId}, 1) into 3 rows with the same English and no approved translation, 1 of them drafts, row saved True");
    }

    [Fact]
    public async Task Handle_WhenTheRowShowsAnotherTextThanThePage_ShouldRefuseAndFillNoRow()
    {
        // Arrange (#1589)
        Translation row = Row(1, polish: "Tekst innej osoby");
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish, SeenTextTags.Of(null));

        // Assert
        result.Error.Code.ShouldBe("Translations.StaleText");
        row.ShownText.ShouldBe("Tekst innej osoby");
        twin.ShownText.ShouldBeNull();
        _saveLedger.RecordCalls.ShouldBe(0);
        CapturingLoggerFactory.LogEntry line = _loggerFactory.Entries.ShouldHaveSingleItem();
        line.EventId.Id.ShouldBe(EventIds.TranslationSaveRefusedAsStale);
        line.Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public async Task Handle_WhenTheRequestNamesNoText_ShouldAskForTheTagAndFillNoRow()
    {
        // Arrange
        Translation row = Row(1);
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish, []);

        // Assert
        result.Error.Code.ShouldBe("Translations.TextTagRequired");
        row.ShownText.ShouldBeNull();
        twin.ShownText.ShouldBeNull();
        _saveLedger.RecordCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenTheRequestNamesNoTextAndTheRowAlreadyShowsTheTypedOne_ShouldStillAskForTheTag()
    {
        // Arrange
        Translation row = Row(1, polish: Polish);
        Translation twin = Row(2);
        GivenRows(row, twin);

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish, []);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.TextTagRequired");
        twin.ShownText.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_WhenTheTextIsStaleAndHasAnotherPlaceholderCount_ShouldNameThePlaceholdersFirst()
    {
        // Arrange: the 400 and 422 checks come before the tag (ADR-0040 amendment of 2026-12-24).
        Translation row = Row(1, polish: "Tekst innej osoby");
        GivenRows(row, Row(2));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(
            row, "Polski <--DO_NOT_TOUCH!-->", SeenTextTags.Of(null));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
    }

    [Fact]
    public async Task Handle_WhenTheTextIsStaleAndTheFillDoesNotFitTheBudget_ShouldNameTheStaleTextFirst()
    {
        // Arrange: two saves do not fit a budget of one (ADR-0072), but the tag is checked before the budget.
        _budgetSettings = SmallBudget(saveLimit: 1);
        Translation row = Row(1, polish: "Tekst innej osoby");
        GivenRows(row, Row(2), Row(3));

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish, SeenTextTags.Of(null));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.StaleText");
    }

    [Fact]
    public async Task Handle_WhenSomeoneElseAlreadySavedTheSameText_ShouldFillOnlyTheEmptyRows()
    {
        // Arrange: the page showed an empty row, and the typed text is in the row by now.
        Translation row = Row(1, polish: Polish, author: TranslatorId.Create());
        Translation twin = Row(2);
        GivenRows(row, twin);
        TranslationProposalId? waitingId = row.WaitingProposalId;

        // Act
        Result<FillIdenticalTranslationsResponse> result = await Fill(row, Polish, SeenTextTags.Of(null));

        // Assert
        result.Value.TranslationSaved.ShouldBeFalse();
        result.Value.FilledCount.ShouldBe(1);
        row.WaitingProposalId.ShouldBe(waitingId);
        twin.ShownText.ShouldBe(Polish);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_ShouldCheckALostCommitWithTheIdOfAProposalItWrote(bool commitLanded)
    {
        // Arrange: this row is unchanged, so the check reads the twin's new proposal. The row's author is
        // someone else, so a check of the row's author would say "not saved" after a commit that landed.
        Translation row = Row(1, polish: Polish, approve: true, author: TranslatorId.Create());
        Translation twin = Row(2);
        GivenRows(row, twin);
        Func<CancellationToken, Task<bool>>? verifySucceeded = null;
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(
                Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(call => verifySucceeded = call.Arg<Func<CancellationToken, Task<bool>>>());
        await CreateHandler(new FakeTimeProvider(FillTime))
            .Handle(new FillIdenticalTranslations.Command(row.Id, Polish, SeenTextTags.Of(Polish)), CancellationToken.None);
        if (commitLanded)
        {
            TranslationProposal copy = twin.WaitingProposal.ShouldNotBeNull();
            _proposalReadModels.Add(new TranslationProposalReadModel(
                copy.Id, twin.Id, Polish, CurrentTranslator, FillTime, FillTime,
                TranslationProposalOrigin.IdenticalTextCopy, copy.CopiedFromProposalId,
                TranslationProposalOutcome.Waiting, null, null));
        }

        // Act
        bool landed = await verifySucceeded!(CancellationToken.None);

        // Assert
        landed.ShouldBe(commitLanded);
    }

    private FillIdenticalTranslations.Handler CreateHandler(TimeProvider? timeProvider = null)
        => new(
            new FillIdenticalTranslations.Validator(),
            _translationRepository,
            _unitOfWork,
            _provisioner,
            new FakeReadDbContext(_readModels, proposals: _proposalReadModels),
            timeProvider ?? new FakeTimeProvider(FillTime),
            new TranslationSaveBudgetGate(
                new StubCurrentUserAccessor(ValueMaybe<IdentityId>.From(IdentityId.Create()), isAdmin: _callerIsAdmin),
                _saveLedger,
                Microsoft.Extensions.Options.Options.Create(_budgetSettings)),
            new RecordingProgressRefreshScheduler(_callOrder),
            new Logger<FillIdenticalTranslations.Handler>(_loggerFactory));

    /// <summary>From a page that shows the row as it is now.</summary>
    private Task<Result<FillIdenticalTranslationsResponse>> Fill(Translation row, string typedText)
        => Fill(row, typedText, SeenTextTags.Of(row.ShownText));

    private Task<Result<FillIdenticalTranslationsResponse>> Fill(
        Translation row, string typedText, IReadOnlyList<EntityTagHeaderValue> seenTags)
        => CreateHandler().Handle(
            new FillIdenticalTranslations.Command(row.Id, typedText, seenTags), CancellationToken.None).AsTask();

    private void GivenRows(Translation row, params Translation[] twins) => GivenRowsForText(Polish, row, twins);

    /// <summary>
    /// The stored row answers the load, the twins answer the count and the load of the rows to fill, and the
    /// read model answers the read-back. The twins answer only for <paramref name="storedText"/>, so a handler
    /// that asks with the text as typed finds none.
    /// </summary>
    private void GivenRowsForText(string storedText, Translation row, params Translation[] twins)
    {
        _translationRepository.GetByIdAsync(row.Id, Arg.Any<CancellationToken>())
            .Returns(Maybe<Translation>.From(row));
        _translationRepository.GetRowsToFillAsync(row.Source, row.Id, storedText, Arg.Any<CancellationToken>())
            .Returns(twins);
        _translationRepository.CountRowsToFillAsync(row.Source, row.Id, storedText, Arg.Any<CancellationToken>())
            .Returns(new RowsToFillCount(twins.Length, twins.Count(twin => twin.Status is TranslationStatus.Draft)));
        _readModels.Add(ReadModelOf(row, CurrentTranslator, Now));
    }

    private Translation Row(
        long gossipId, string source = Source, string? polish = null, bool approve = false, TranslatorId? author = null)
    {
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            VersionId,
            Now).Value;

        if (polish is not null)
        {
            TranslationProposalSeed.Propose(row, polish, author ?? CurrentTranslator, Now);
        }

        if (approve)
        {
            TranslationProposalSeed.ApproveWaiting(row, CurrentTranslator, Now.AddHours(1));
        }

        return row;
    }

    private static TranslationReadModel ReadModelOf(Translation translation, TranslatorId? submittedById, DateTimeOffset updatedAt)
        => new(
            translation.Id,
            translation.FragmentKey.FileId,
            translation.FragmentKey.GossipId,
            translation.Source.Text,
            translation.Source.ArgsOrder,
            translation.Source.ArgsId,
            translation.TranslatedText,
            translation.PreviousSourceText,
            submittedById,
            null,
            translation.Status,
            translation.IntroducedInVersion,
            translation.LastSourceChangeInVersion,
            translation.RemovedInVersion,
            translation.CreatedAt,
            updatedAt);

    private static TranslationSaveBudgetSettings SmallBudget(int saveLimit)
        => new()
        {
            SaveLimit = saveLimit,
            SaveAlertThreshold = saveLimit,
            OverwriteLimit = saveLimit,
            OverwriteAlertThreshold = saveLimit
        };

    /// <summary>Room for every save, so only the overwrites can be refused.</summary>
    private static TranslationSaveBudgetSettings OverwriteBudget(int overwriteLimit)
        => new()
        {
            SaveLimit = 100,
            SaveAlertThreshold = 100,
            OverwriteLimit = overwriteLimit,
            OverwriteAlertThreshold = overwriteLimit
        };

    private static string OverwriteLine(long gossipId, TranslationStatus previousStatus)
        => $"{TranslationSaveBudgetLogText.OverwrittenPrefix} translator {CurrentTranslator.Value} replaced the Polish of "
            + $"({FileId}, {gossipId}), previous status {previousStatus}, budgeted True";

    private List<CapturingLoggerFactory.LogEntry> BudgetEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.TranslationSaveBudgetWarning)
            .ToList();

    private List<CapturingLoggerFactory.LogEntry> OverwriteEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.TranslationOverwritten)
            .ToList();

    private List<CapturingLoggerFactory.LogEntry> FillRefusedEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.IdenticalRowsFillRefused)
            .ToList();

    private List<CapturingLoggerFactory.LogEntry> FilledEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.IdenticalRowsFilled)
            .ToList();
}

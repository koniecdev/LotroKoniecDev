using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API;
using LotroKoniecDev.TranslationSystem.API.Auth.Provisioning;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.SaveBudget;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Net.Http.Headers;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Translations;

public sealed class SaveTranslatedTextHandlerTests
{
    private const int FileId = 620756992;
    private const string SubmitterName = "Aragorn";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly GameVersionId VersionId = GameVersionId.Create();
    private static readonly TranslatorId CurrentTranslator = TranslatorId.Create();

    // The provisioner and the progress scheduler are internal, which NSubstitute cannot proxy, so each
    // gets a hand-written double.
    private readonly ITranslationRepository _translationRepository = Substitute.For<ITranslationRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly List<TranslationReadModel> _readModels = [];
    private readonly List<string> _callOrder = [];

    private readonly InMemorySaveLedger _saveLedger = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();

    private StubTranslatorProvisioner _provisioner = new(Result.Success(CurrentTranslator));
    private TranslationSaveBudgetSettings _budgetSettings = new();
    private bool _callerIsAdmin;
    private Translation? _storedRow;

    public SaveTranslatedTextHandlerTests()
    {
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add(nameof(IUnitOfWork.SaveChangesInTransactionAsync)));
    }

    [Fact]
    public async Task Handle_WhenTranslatedTextEmpty_ShouldReturnValidationError()
    {
        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("   "), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTranslatedTextLongerThanTheDatAllows_ShouldReturnValidationError()
    {
        // Arrange: the patcher could never write this row (#598).
        GivenStoredRow(Untranslated());
        string tooLong = new('ż', DatFormatConstants.MaxTranslatedTextLength + 1);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(tooLong), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTranslatedTextExactlyAtTheDatLimit_ShouldPersist()
    {
        // Arrange: the boundary itself is legal.
        Translation row = Untranslated();
        GivenStoredRow(row);
        string atLimit = new('ż', DatFormatConstants.MaxTranslatedTextLength);
        GivenReadBack(row, atLimit);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(atLimit), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.TranslatedText.ShouldBe(atLimit);
    }

    [Theory]
    [InlineData("Wi\u0007taj", "Witaj")]
    [InlineData("\0Witaj\u001B", "Witaj")]
    [InlineData("Witaj\u2028świecie", "Witaj świecie")]
    [InlineData("Witaj\u0007\r\n", "Witaj")]
    [InlineData("biało\u001Eczerwony", "biało-czerwony")]
    public async Task Handle_WhenTheTextHoldsCharactersTheGameDoesNotUse_ShouldStoreItWithoutThem(
        string typedText, string expected)
    {
        // Arrange
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, expected);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(typedText), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.TranslatedText.ShouldBe(expected);
        row.WaitingProposal.ShouldNotBeNull().Text.Value.ShouldBe(expected);
    }

    [Theory]
    [InlineData("\u0007")]
    [InlineData("\0\u001B")]
    [InlineData("\u2028")]
    public async Task Handle_WhenTheTextHoldsOnlyCharactersTheGameDoesNotUse_ShouldReturnValidationError(string typedText)
    {
        // Arrange
        GivenStoredRow(Untranslated());

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(typedText), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
        _saveLedger.RecordCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenRemovingACharacterMakesAPlaceholder_ShouldCountItAndRefuse()
    {
        // Arrange: counted before the removal, the stored text would hold one placeholder more than the English.
        Translation row = Untranslated(source: "Hail!");
        GivenStoredRow(row);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Witaj <--DO_NOT_\u0007TOUCH!-->!"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        row.TranslatedText.ShouldBeNull();
        _saveLedger.RecordCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenOnlyCharactersTheGameDoesNotUsePassTheDatLimit_ShouldPersist()
    {
        // Arrange: the limit counts the text that is stored.
        Translation row = Untranslated();
        GivenStoredRow(row);
        string atLimit = new('ż', DatFormatConstants.MaxTranslatedTextLength);
        GivenReadBack(row, atLimit);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command($"{atLimit}\u0007"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.TranslatedText.ShouldBe(atLimit);
    }

    [Fact]
    public async Task Handle_WhenTheRequestCarriesNoText_ShouldReturnValidationError()
    {
        // Arrange: JSON can send null in a property the contract calls non-nullable.
        GivenStoredRow(Untranslated());

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(null!), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
    }

    [Fact]
    public async Task Handle_WhenProvisioningFails_ShouldReturnFailureAndNotPersist()
    {
        // Arrange: a token without a usable subject must never be attributed.
        Translation row = Untranslated();
        GivenStoredRow(row);
        _provisioner = new StubTranslatorProvisioner(Result.Failure<TranslatorId>(new Error(
            "Translators.Unauthenticated", "no subject", TypeOfError.Forbidden)));

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Polski"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translators.Unauthenticated");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenRowUnknown_ShouldReturnNotFound()
    {
        // Arrange
        _translationRepository.GetByIdAsync(Arg.Any<TranslationId>(), Arg.Any<CancellationToken>())
            .Returns(Maybe<Translation>.None);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Polski"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.NotFound");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenRowRemoved_ShouldReturnConflictAndNotPersist()
    {
        // Arrange: a soft-removed row is excluded from translation work (spec 0001).
        Translation removed = Untranslated();
        TranslationProposalSeed.Propose(removed, "Polski", CurrentTranslator, Now);
        removed.MarkRemoved(VersionId, Now.AddHours(1));
        GivenStoredRow(removed);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.CannotEditRemoved");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_OnUntranslatedRow_ShouldAddAWaitingProposalAndStampTheSubmitter()
    {
        // Arrange
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Status.ShouldBe(TranslationStatus.Draft);
        result.Value.TranslatedText.ShouldBe("Witaj");
        result.Value.Submitter.ShouldNotBeNull();
        result.Value.Submitter.Id.ShouldBe(CurrentTranslator);
        result.Value.Submitter.DisplayName.ShouldBe(SubmitterName);
        row.SubmittedById.ShouldBe(CurrentTranslator);
        TranslationProposal proposal = row.WaitingProposal.ShouldNotBeNull();
        row.WaitingProposalId.ShouldBe(proposal.Id);
        proposal.Text.Value.ShouldBe("Witaj");
        await _unitOfWork.Received(1).SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_OnApprovedRow_ShouldKeepTheRowApprovedWithTheLiveText()
    {
        // Arrange: a save never changes what players get (spec 0014, Q1), so the handler takes no rebuild at all.
        Translation approved = Untranslated();
        TranslationProposal live = TranslationProposalSeed.ProposeAndApprove(
            approved, "Stary polski", CurrentTranslator, CurrentTranslator, Now, Now.AddHours(1));
        GivenStoredRow(approved);
        GivenReadBack(approved, "Stary polski", TranslationStatus.Approved);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        approved.Status.ShouldBe(TranslationStatus.Approved);
        approved.TranslatedText.ShouldBe("Stary polski");
        approved.LiveProposalId.ShouldBe(live.Id);
        approved.WaitingProposal.ShouldNotBeNull().Text.Value.ShouldBe("Nowy polski");
    }

    [Fact]
    public async Task Handle_WhileAProposalWaits_ShouldReplaceIt()
    {
        // Arrange
        Translation row = Untranslated();
        TranslationProposal first = TranslationProposalSeed.Propose(row, "Pierwszy", CurrentTranslator, Now);
        GivenStoredRow(row);
        GivenReadBack(row, "Drugi");

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Drugi"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        first.Outcome.ShouldBe(TranslationProposalOutcome.Replaced);
        row.WaitingProposalId.ShouldNotBe(first.Id);
        row.WaitingProposal.ShouldNotBeNull().Text.Value.ShouldBe("Drugi");
    }

    [Fact]
    public async Task Handle_WhenTheDomainFindsTheWaitingProposalAlreadyDecided_ShouldReturnAConflict()
    {
        // Arrange: the domain's defensive check (ADR-0078 §6); the API reads the row and its proposals in one
        // statement, so only a row in this state reaches it.
        Translation row = Untranslated();
        TranslationProposal first = TranslationProposalSeed.Propose(row, "Pierwszy", CurrentTranslator, Now);
        typeof(TranslationProposal).GetProperty(nameof(TranslationProposal.Outcome))!
            .SetValue(first, TranslationProposalOutcome.Replaced);
        GivenStoredRow(row);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Drugi"), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.ChangedMeanwhile");
        result.Error.Type.ShouldBe(TypeOfError.Conflict);
        row.WaitingProposal.ShouldBeSameAs(first);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_OnNeedsReviewRow_ShouldKeepTheStatusAndThePreviousSource()
    {
        // Arrange: stale Polish never goes back into the file under changed English (spec 0014, ADR-0047).
        Translation needsReview = Untranslated(source: "Old English");
        TranslationProposalSeed.Propose(needsReview, "Stary polski", CurrentTranslator, Now);
        needsReview.ApplySourceChange(TranslationSource.Create("New English", null, null).Value, VersionId, Now.AddHours(1));
        GivenStoredRow(needsReview);
        GivenReadBack(needsReview, "Nowy polski", TranslationStatus.NeedsReview);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        needsReview.Status.ShouldBe(TranslationStatus.NeedsReview);
        needsReview.PreviousSourceText.ShouldBe("Old English");
        needsReview.TranslatedText.ShouldBe("Nowy polski");
    }

    [Theory]
    [InlineData("Hail <--DO_NOT_TOUCH!-->!", "Witaj!")]
    [InlineData("Hail <--DO_NOT_TOUCH!-->!", "Witaj <--DO_NOT_TOUCH!--> <--DO_NOT_TOUCH!-->!")]
    [InlineData("Hail!", "Witaj <--DO_NOT_TOUCH!-->!")]
    [InlineData("Hail!", "Witaj <--DO_NOT_TOUCH!--><--DO_NOT_TOUCH!-->!")]
    public async Task Handle_WhenThePlaceholderCountDiffersFromTheEnglish_ShouldRefuseBeforeThePermit(
        string english, string polish)
    {
        // Arrange: the permit commits on its own, so a later refusal would spend it on a save that
        // never happened (#1437).
        Translation row = Untranslated(source: english);
        GivenStoredRow(row);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(polish), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
        row.TranslatedText.ShouldBeNull();
        row.Status.ShouldBe(TranslationStatus.Untranslated);
        _saveLedger.RecordCalls.ShouldBe(0);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenThePlaceholderCountMatchesTheEnglish_ShouldPersist()
    {
        // Arrange
        Translation row = Untranslated(source: "Hail <--DO_NOT_TOUCH!-->, friend of <--DO_NOT_TOUCH!-->!");
        GivenStoredRow(row);
        const string polish = "Witaj, <--DO_NOT_TOUCH!-->, przyjacielu <--DO_NOT_TOUCH!-->!";
        GivenReadBack(row, polish);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(polish), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.TranslatedText.ShouldBe(polish);
    }

    [Fact]
    public async Task Handle_OnNeedsReviewRow_ShouldCheckThePlaceholdersAgainstTheCurrentEnglish()
    {
        // Arrange: the old English had one placeholder and the new one has none.
        Translation needsReview = Untranslated(source: "Hail <--DO_NOT_TOUCH!-->!");
        TranslationProposalSeed.Propose(needsReview, "Witaj <--DO_NOT_TOUCH!-->!", CurrentTranslator, Now);
        needsReview.ApplySourceChange(TranslationSource.Create("Hail!", null, null).Value, VersionId, Now.AddHours(1));
        GivenStoredRow(needsReview);
        GivenReadBack(needsReview, "Witaj!");

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Witaj!"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        needsReview.TranslatedText.ShouldBe("Witaj!");
    }

    [Fact]
    public async Task Handle_OnNeedsReviewRow_WhenThePolishFitsOnlyThePreviousEnglish_ShouldRefuse()
    {
        // Arrange: the file ships against the current English, so the previous one never counts.
        Translation needsReview = Untranslated(source: "Hail <--DO_NOT_TOUCH!-->!");
        TranslationProposalSeed.Propose(needsReview, "Witaj <--DO_NOT_TOUCH!-->!", CurrentTranslator, Now);
        needsReview.ApplySourceChange(TranslationSource.Create("Hail!", null, null).Value, VersionId, Now.AddHours(1));
        GivenStoredRow(needsReview);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Witaj ponownie <--DO_NOT_TOUCH!-->!"), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        needsReview.TranslatedText.ShouldBe("Witaj <--DO_NOT_TOUCH!-->!");
        needsReview.Status.ShouldBe(TranslationStatus.NeedsReview);
    }

    [Fact]
    public async Task Handle_WhenTheSaveBudgetIsSpent_ShouldReturn429CodeAndNotPersist()
    {
        // Arrange
        _budgetSettings = SmallBudget(saveLimit: 2, overwriteLimit: 2);
        _saveLedger.Seed(CurrentTranslator, saves: 2, overwrites: 0);
        Translation row = Untranslated();
        GivenStoredRow(row);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.SaveBudgetExhausted");
        result.Error.Type.ShouldBe(TypeOfError.TooManyRequests);
        row.TranslatedText.ShouldBeNull();
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTheSaveBudgetIsSpent_ShouldAnswerWithTheSavesOwnMessage()
    {
        // Arrange: the fill's message names a number of rows; a single save keeps its own (#1587).
        _budgetSettings = SmallBudget(saveLimit: 2, overwriteLimit: 2);
        _saveLedger.Seed(CurrentTranslator, saves: 2, overwrites: 0);
        GivenStoredRow(Untranslated());

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        result.Error.Message.ShouldBe(TranslationSaveBudgetErrors.SaveBudgetExhausted(2, 24).Message);
    }

    [Fact]
    public async Task Handle_WhenRefused_ShouldHandThePermitBack()
    {
        // Arrange: a refused attempt spends nothing, so the account stays exactly at its limit.
        _budgetSettings = SmallBudget(saveLimit: 2, overwriteLimit: 2);
        _saveLedger.Seed(CurrentTranslator, saves: 2, overwrites: 0);
        GivenStoredRow(Untranslated());

        // Act
        await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(2, 0));
    }

    [Theory]
    [InlineData(TranslationSeed.Draft)]
    [InlineData(TranslationSeed.Approved)]
    public async Task Handle_WhenTheOverwriteBudgetIsSpent_ShouldRefuseARowThatHasPolish(TranslationSeed seed)
    {
        // Arrange
        _budgetSettings = SmallBudget(saveLimit: 10, overwriteLimit: 1);
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 1);
        Translation row = Translated(seed);
        GivenStoredRow(row);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.OverwriteBudgetExhausted");
        row.TranslatedText.ShouldBe("Stary polski");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenOnlyTheOverwriteBudgetIsSpent_ShouldStillSaveAnUntranslatedRow()
    {
        // Arrange
        _budgetSettings = SmallBudget(saveLimit: 10, overwriteLimit: 1);
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 1);
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.TranslatedText.ShouldBe("Witaj");
    }

    [Fact]
    public async Task Handle_WhenBothBudgetsAreSpent_ShouldAnswerWithTheSaveRefusalAndOneWarning()
    {
        // Arrange: the overwrite answer would tell the translator that untranslated rows still go
        // through, which is false here.
        _budgetSettings = SmallBudget(saveLimit: 1, overwriteLimit: 1);
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 1);
        GivenStoredRow(Translated(TranslationSeed.Draft));

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("Translations.SaveBudgetExhausted");
        CapturingLoggerFactory.LogEntry warning = BudgetEntries().ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.Message.ShouldContain("budget Saves, outcome Refused");
    }

    [Fact]
    public async Task Handle_WhenTheCallerIsAnAdmin_ShouldNeitherSpendNorBeRefused()
    {
        // Arrange: admins already approve, import and delete versions, so a cap protects nothing.
        _callerIsAdmin = true;
        _budgetSettings = SmallBudget(saveLimit: 1, overwriteLimit: 1);
        _saveLedger.Seed(CurrentTranslator, saves: 5, overwrites: 5);
        Translation row = Translated(TranslationSeed.Approved);
        GivenStoredRow(row);
        GivenReadBack(row, "Nowy polski");

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _saveLedger.RecordCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenASaveReplacesPolish_ShouldLogTheOverwriteAtInformationAfterTheCommit()
    {
        // Arrange
        Translation row = Translated(TranslationSeed.Approved);
        GivenStoredRow(row);
        GivenReadBack(row, "Nowy polski");
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add($"log entries at commit: {OverwriteEntries().Count}"));

        // Act
        await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        CapturingLoggerFactory.LogEntry entry = OverwriteEntries().ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldStartWith(TranslationSaveBudgetLogText.OverwrittenPrefix);
        entry.Message.ShouldContain(CurrentTranslator.Value.ToString());
        entry.Message.ShouldContain("previous status Approved, budgeted True");
        _callOrder.ShouldContain("log entries at commit: 0");
    }

    [Fact]
    public async Task Handle_WhenAnAdminReplacesPolish_ShouldLogTheOverwriteAsNotBudgeted()
    {
        // Arrange: the daily report counts the overwrites of every account, admins included (ADR-0072 §6).
        _callerIsAdmin = true;
        Translation row = Translated(TranslationSeed.Draft);
        GivenStoredRow(row);
        GivenReadBack(row, "Nowy polski");

        // Act
        await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        OverwriteEntries().ShouldHaveSingleItem().Message.ShouldContain("budgeted False");
    }

    [Fact]
    public async Task Handle_OnAnUntranslatedRow_ShouldLogNoOverwrite()
    {
        // Arrange
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");

        // Act
        await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        OverwriteEntries().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_WhenASaveIsStored_ShouldLogItOnceAtInformationAfterTheCommit(bool replacesPolish)
    {
        // Arrange
        Translation row = replacesPolish ? Translated(TranslationSeed.Approved) : Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Nowy polski");
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add($"log entries at commit: {SavedEntries().Count}"));

        // Act
        await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert: it starts with neither prefix, so nobody reads it as an overwrite or a budget warning.
        CapturingLoggerFactory.LogEntry entry = SavedEntries().ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldBe(
            $"Translation saved: translator {CurrentTranslator.Value} saved the Polish of ({row.FragmentKey.FileId}, {row.FragmentKey.GossipId})");
        entry.Message.ShouldNotStartWith(TranslationSaveBudgetLogText.OverwrittenPrefix);
        entry.Message.ShouldNotStartWith(TranslationSaveBudgetLogText.BudgetPrefix);
        _callOrder.ShouldContain("log entries at commit: 0");
    }

    [Fact]
    public async Task Handle_WhenTheOverwriteIsRefused_ShouldLogNoOverwriteAndNoSave()
    {
        // Arrange: a refused save changed no text, so it must not count as an overwrite (ADR-0072 §6).
        _budgetSettings = SmallBudget(saveLimit: 10, overwriteLimit: 1);
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 1);
        GivenStoredRow(Translated(TranslationSeed.Draft));

        // Act
        await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        OverwriteEntries().ShouldBeEmpty();
        SavedEntries().ShouldBeEmpty();
        BudgetEntries().ShouldHaveSingleItem().Message.ShouldContain("budget Overwrites, outcome Refused");
    }

    [Fact]
    public async Task Handle_WhenTheClientLeavesAfterThePermitIsTaken_ShouldStillHandTheRefusedPermitBack()
    {
        // Arrange: the request is cancelled right after the permit is recorded.
        _budgetSettings = SmallBudget(saveLimit: 2, overwriteLimit: 2);
        _saveLedger.Seed(CurrentTranslator, saves: 2, overwrites: 0);
        GivenStoredRow(Untranslated());
        using CancellationTokenSource request = new();
        _saveLedger.CancelAfterRecord = request;

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Witaj"), request.Token);

        // Assert
        result.Error.Code.ShouldBe("Translations.SaveBudgetExhausted");
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(2, 0));
    }

    [Theory]
    [InlineData(RejectedBeforeTheSave.InvalidText)]
    [InlineData(RejectedBeforeTheSave.UnknownRow)]
    [InlineData(RejectedBeforeTheSave.RemovedRow)]
    [InlineData(RejectedBeforeTheSave.NothingToTranslate)]
    [InlineData(RejectedBeforeTheSave.PlaceholderMismatch)]
    [InlineData(RejectedBeforeTheSave.StaleText)]
    [InlineData(RejectedBeforeTheSave.NoTextTag)]
    public async Task Handle_WhenTheRequestIsRejectedBeforeTheSave_ShouldSpendNoPermit(RejectedBeforeTheSave reason)
    {
        // Arrange
        string text = "Polski";
        IReadOnlyList<EntityTagHeaderValue>? seenTags = null;
        switch (reason)
        {
            case RejectedBeforeTheSave.InvalidText:
                GivenStoredRow(Untranslated());
                text = "   ";
                break;
            case RejectedBeforeTheSave.UnknownRow:
                _translationRepository.GetByIdAsync(Arg.Any<TranslationId>(), Arg.Any<CancellationToken>())
                    .Returns(Maybe<Translation>.None);
                break;
            case RejectedBeforeTheSave.RemovedRow:
                Translation removed = Translated(TranslationSeed.Draft);
                removed.MarkRemoved(VersionId, Now);
                GivenStoredRow(removed);
                break;
            case RejectedBeforeTheSave.NothingToTranslate:
                GivenStoredRow(Untranslated(source: "DNT - Blah!"));
                break;
            case RejectedBeforeTheSave.PlaceholderMismatch:
                GivenStoredRow(Untranslated());
                text = "Polski <--DO_NOT_TOUCH!-->";
                break;
            case RejectedBeforeTheSave.StaleText:
                GivenStoredRow(Translated(TranslationSeed.Draft));
                seenTags = SeenTextTags.Of("Tekst sprzed zmiany");
                break;
            case RejectedBeforeTheSave.NoTextTag:
                GivenStoredRow(Translated(TranslationSeed.Draft));
                seenTags = [];
                break;
        }

        SaveTranslatedText.Command command = Command(text);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            command with { SeenTags = seenTags ?? command.SeenTags }, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        _saveLedger.RecordCalls.ShouldBe(0);
        _callOrder.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(TranslationSeed.Draft)]
    [InlineData(TranslationSeed.Approved)]
    public async Task Handle_WhenTheRowShowsAnotherTextThanThePage_ShouldRefuseAndChangeNothing(TranslationSeed seed)
    {
        // Arrange (#1589)
        Translation row = Translated(seed);
        GivenStoredRow(row);
        DateTimeOffset updatedAt = row.UpdatedAt;

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Nowy polski") with { SeenTags = SeenTextTags.Of(null) }, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("Translations.StaleText");
        result.Error.Type.ShouldBe(TypeOfError.PreconditionFailed);
        row.ShownText.ShouldBe("Stary polski");
        row.UpdatedAt.ShouldBe(updatedAt);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenAnotherTextWaitsSinceThePageShowedTheLiveOne_ShouldRefuse()
    {
        // Arrange: the live text is still the one the page showed, but the row shows the text that waits.
        Translation row = Translated(TranslationSeed.Approved);
        TranslationProposalSeed.Propose(row, "Poprawka innej osoby", TranslatorId.Create(), Now.AddHours(2));
        GivenStoredRow(row);

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Nowy polski") with { SeenTags = SeenTextTags.Of("Stary polski") }, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("Translations.StaleText");
        row.ShownText.ShouldBe("Poprawka innej osoby");
    }

    [Fact]
    public async Task Handle_WhenTheRequestNamesNoText_ShouldAskForTheTagAndLogOneInformationLineNoAlertCounts()
    {
        // Arrange
        GivenStoredRow(Translated(TranslationSeed.Draft));

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Nowy polski") with { SeenTags = [] }, CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe("Translations.TextTagRequired");
        result.Error.Type.ShouldBe(TypeOfError.PreconditionRequired);
        CapturingLoggerFactory.LogEntry line = _loggerFactory.Entries.ShouldHaveSingleItem();
        line.EventId.Id.ShouldBe(EventIds.TranslationSaveRefusedWithNoTextTag);
        line.Level.ShouldBe(LogLevel.Information);
        line.Message.ShouldBe(
            $"Translation save refused: translator {CurrentTranslator.Value} did not name the text of ({FileId}, 1) to replace");
        line.Message.ShouldNotStartWith(TranslationSaveBudgetLogText.BudgetPrefix);
        line.Message.ShouldNotStartWith(TranslationSaveBudgetLogText.OverwrittenPrefix);
    }

    [Fact]
    public async Task Handle_WhenTheRequestNamesNoTextAndTheRowAlreadyShowsTheTypedOne_ShouldStillAskForTheTag()
    {
        // Arrange: a text the row already shows passes with any tag, but not with none (#1589).
        GivenStoredRow(Translated(TranslationSeed.Draft));

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Stary polski") with { SeenTags = [] }, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.TextTagRequired");
    }

    [Fact]
    public async Task Handle_WhenTheRowShowsAnotherTextThanThePage_ShouldLogOneInformationLineNoAlertCounts()
    {
        // Arrange
        Translation row = Translated(TranslationSeed.Draft);
        GivenStoredRow(row);

        // Act
        await CreateHandler().Handle(
            Command("Nowy polski") with { SeenTags = SeenTextTags.Of("Tekst sprzed zmiany") }, CancellationToken.None);

        // Assert
        CapturingLoggerFactory.LogEntry line = _loggerFactory.Entries.ShouldHaveSingleItem();
        line.EventId.Id.ShouldBe(EventIds.TranslationSaveRefusedAsStale);
        line.Level.ShouldBe(LogLevel.Information);
        line.Message.ShouldBe(
            $"Translation save refused: the text of ({FileId}, 1) changed after translator {CurrentTranslator.Value} opened it");
        line.Message.ShouldNotStartWith(TranslationSaveBudgetLogText.BudgetPrefix);
        line.Message.ShouldNotStartWith(TranslationSaveBudgetLogText.OverwrittenPrefix);
    }

    [Theory]
    [InlineData("Stary polski", TranslationStatus.Draft)]
    [InlineData("Stary polski\r\n", TranslationStatus.Draft)]
    [InlineData("Stary\u0007 polski", TranslationStatus.Draft)]
    [InlineData("Stary polski", TranslationStatus.Approved)]
    [InlineData("Stary polski", TranslationStatus.NeedsReview)]
    public async Task Handle_WhenTheRowAlreadyShowsTheTypedText_ShouldSucceedAndWriteNothing(
        string typedText, TranslationStatus status)
    {
        // Arrange: a retry, or two people who typed the same text, so the tag is another text's (#1589).
        Translation row = Translated(status is TranslationStatus.Draft ? TranslationSeed.Draft : TranslationSeed.Approved);
        if (status is TranslationStatus.NeedsReview)
        {
            row.ApplySourceChange(TranslationSource.Create("New English", null, null).Value, GameVersionId.Create(), Now.AddHours(2));
        }

        GivenStoredRow(row);
        GivenReadBack(row, "Stary polski", status);
        TranslationProposalId? waitingId = row.WaitingProposalId;
        DateTimeOffset updatedAt = row.UpdatedAt;

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command(typedText) with { SeenTags = SeenTextTags.Of("Tekst sprzed zmiany") }, CancellationToken.None);

        // Assert
        result.Value.TranslatedText.ShouldBe("Stary polski");
        row.Status.ShouldBe(status);
        row.WaitingProposalId.ShouldBe(waitingId);
        row.UpdatedAt.ShouldBe(updatedAt);
        _saveLedger.RecordCalls.ShouldBe(0);
        _loggerFactory.Entries.ShouldBeEmpty();
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenOneOfTheSentTagsNamesTheShownText_ShouldSave()
    {
        // Arrange: If-Match is a list (RFC 9110 §13.1.1).
        Translation row = Translated(TranslationSeed.Draft);
        GivenStoredRow(row);
        GivenReadBack(row, "Nowy polski");

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Nowy polski") with { SeenTags = [.. SeenTextTags.Of(null), .. SeenTextTags.Of("Stary polski")] },
            CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.ShownText.ShouldBe("Nowy polski");
    }

    [Theory]
    [InlineData("Nowy polski")]
    [InlineData("Stary polski")]
    public async Task Handle_WhenTheRowIsGoneBeforeTheAnswerIsRead_ShouldReturnNotFound(string typedText)
    {
        // Arrange: the read model has no such row, after a save and after a text the row already showed.
        GivenStoredRow(Translated(TranslationSeed.Draft));

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command(typedText), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.NotFound");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_WhenTheRowIsRemovedAndTheSaveDoesNotNameItsText_ShouldNameTheRemovalFirst(bool sendsATag)
    {
        // Arrange: the 400 and 422 checks come before the tag (ADR-0040 amendment of 2026-12-24).
        Translation removed = Translated(TranslationSeed.Draft);
        removed.MarkRemoved(VersionId, Now);
        GivenStoredRow(removed);
        IReadOnlyList<EntityTagHeaderValue> seenTags = sendsATag ? SeenTextTags.Of("Tekst sprzed zmiany") : [];

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Nowy polski") with { SeenTags = seenTags }, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.CannotEditRemoved");
        _loggerFactory.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheTextIsStaleAndHasAnotherPlaceholderCount_ShouldNameThePlaceholdersFirst()
    {
        // Arrange
        GivenStoredRow(Translated(TranslationSeed.Draft));

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(
            Command("Polski <--DO_NOT_TOUCH!-->") with { SeenTags = SeenTextTags.Of("Tekst sprzed zmiany") },
            CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
    }

    [Fact]
    public async Task Handle_WhenAFaultHidesTheCommit_ShouldAskWhetherTheNewProposalWasStored()
    {
        // Arrange: the check runs only when the commit's outcome is unknown; a plain retry would insert the
        // proposal a second time and fail on its key.
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");
        List<TranslationProposalReadModel> stored = [];
        Func<CancellationToken, Task<bool>>? verify = null;
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(
                Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(call => verify = call.ArgAt<Func<CancellationToken, Task<bool>>>(0));
        await CreateHandler(new FakeReadDbContext(_readModels, proposals: stored)).Handle(Command("Witaj"), CancellationToken.None);
        TranslationProposal written = row.WaitingProposal.ShouldNotBeNull();

        // Act
        bool beforeTheCommit = await verify.ShouldNotBeNull()(CancellationToken.None);
        stored.Add(new TranslationProposalReadModel(
            written.Id,
            written.TranslationId,
            written.Text.Value,
            written.AuthorId,
            written.CreatedAt,
            written.WrittenAt,
            written.Origin,
            written.CopiedFromProposalId,
            written.Outcome,
            written.DecidedById,
            written.DecidedAt));
        bool afterTheCommit = await verify(CancellationToken.None);

        // Assert
        beforeTheCommit.ShouldBeFalse();
        afterTheCommit.ShouldBeTrue();
    }

    [Fact]
    public async Task Handle_WhenTheSaveFailsAfterThePermit_ShouldKeepThePermitAndLogNoOverwriteAndNoSave()
    {
        // Arrange: a failed save changed no text, and handing the permit back could not run when the
        // database is what failed (ADR-0072 §4).
        GivenStoredRow(Translated(TranslationSeed.Draft));
        _unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("database down")));

        // Act
        await Should.ThrowAsync<InvalidOperationException>(
            async () => await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None));

        // Assert
        _saveLedger.CountFor(CurrentTranslator).ShouldBe(new TranslationSaveCounts(1, 1));
        OverwriteEntries().ShouldBeEmpty();
        SavedEntries().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Handle_AtOrAboveTheSaveAlertThreshold_ShouldLogOneWarningPerSave(int earlierSaves)
    {
        // Arrange: threshold 3, so the 3rd save is the first to warn and the 4th warns again.
        _budgetSettings = new TranslationSaveBudgetSettings
        {
            SaveLimit = 10, SaveAlertThreshold = 3, OverwriteLimit = 10, OverwriteAlertThreshold = 10
        };
        _saveLedger.Seed(CurrentTranslator, saves: earlierSaves, overwrites: 0);
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");

        // Act
        Result<TranslationDetailResponse> result = await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        CapturingLoggerFactory.LogEntry warning = BudgetEntries().ShouldHaveSingleItem();
        warning.Level.ShouldBe(LogLevel.Warning);
        warning.EventId.Id.ShouldBe(EventIds.TranslationSaveBudgetWarning);
        warning.Message.ShouldStartWith(TranslationSaveBudgetLogText.BudgetPrefix);
        warning.Message.ShouldContain($"budget Saves, outcome AlertThreshold, {earlierSaves + 1} with this save");
    }

    [Fact]
    public async Task Handle_BelowTheSaveAlertThreshold_ShouldLogNoWarning()
    {
        // Arrange
        _budgetSettings = new TranslationSaveBudgetSettings
        {
            SaveLimit = 10, SaveAlertThreshold = 3, OverwriteLimit = 10, OverwriteAlertThreshold = 10
        };
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 0);
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");

        // Act
        await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        BudgetEntries().ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_AtTheOverwriteAlertThreshold_ShouldLogTheOverwriteWarning()
    {
        // Arrange
        _budgetSettings = new TranslationSaveBudgetSettings
        {
            SaveLimit = 10, SaveAlertThreshold = 10, OverwriteLimit = 5, OverwriteAlertThreshold = 2
        };
        _saveLedger.Seed(CurrentTranslator, saves: 1, overwrites: 1);
        Translation row = Translated(TranslationSeed.Draft);
        GivenStoredRow(row);
        GivenReadBack(row, "Nowy polski");

        // Act
        await CreateHandler().Handle(Command("Nowy polski"), CancellationToken.None);

        // Assert
        BudgetEntries().ShouldHaveSingleItem().Message
            .ShouldContain("budget Overwrites, outcome AlertThreshold, 2 with this save, limit 5 per 24 h");
    }

    [Fact]
    public async Task Handle_WhenTheTextIsSaved_ShouldScheduleACountOfTheHomePageNumbersAfterTheCommit()
    {
        // Arrange
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");

        // Act
        await CreateHandler().Handle(Command("Witaj"), CancellationToken.None);

        // Assert
        _callOrder.ShouldBe([
            nameof(IUnitOfWork.SaveChangesInTransactionAsync), nameof(IPublicProgressRefreshScheduler.ScheduleRefresh)]);
    }

    [Fact]
    public async Task Handle_WhenTheClientLeavesRightAfterTheCommit_ShouldStillScheduleTheCount()
    {
        // Arrange
        Translation row = Untranslated();
        GivenStoredRow(row);
        GivenReadBack(row, "Witaj");
        using CancellationTokenSource clientLeaves = new();
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => clientLeaves.Cancel());

        // Act: the read of the answer follows the token.
        await Should.ThrowAsync<OperationCanceledException>(
            CreateHandler().Handle(Command("Witaj"), clientLeaves.Token).AsTask());

        // Assert
        _callOrder.ShouldContain(nameof(IPublicProgressRefreshScheduler.ScheduleRefresh));
    }

    [Fact]
    public async Task Handle_WhenTheRowAlreadyShowsTheText_ShouldStillScheduleACount()
    {
        // Arrange: a first attempt that committed and then failed before its signal looks like this.
        Translation row = Translated(TranslationSeed.Draft);
        GivenStoredRow(row);
        GivenReadBack(row, row.ShownText!);

        // Act
        Result<TranslationDetailResponse> result =
            await CreateHandler().Handle(Command(row.ShownText!), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _callOrder.ShouldBe([nameof(IPublicProgressRefreshScheduler.ScheduleRefresh)]);
    }

    private SaveTranslatedText.Handler CreateHandler(IApplicationReadDbContext? readDbContext = null)
        => new(
            new SaveTranslatedText.Validator(),
            _translationRepository,
            _unitOfWork,
            _provisioner,
            readDbContext ?? new FakeReadDbContext(_readModels),
            new FakeTimeProvider(Now.AddDays(1)),
            new TranslationSaveBudgetGate(
                new StubCurrentUserAccessor(ValueMaybe<IdentityId>.From(IdentityId.Create()), isAdmin: _callerIsAdmin),
                _saveLedger,
                Microsoft.Extensions.Options.Options.Create(_budgetSettings)),
            new RecordingProgressRefreshScheduler(_callOrder),
            new Logger<SaveTranslatedText.Handler>(_loggerFactory));

    /// <summary>From a page that shows the stored row as it is now.</summary>
    private SaveTranslatedText.Command Command(string text)
        => new(TranslationId.Create(), text, SeenTextTags.Of(_storedRow?.ShownText));

    private static Translation Untranslated(int gossipId = 1, string source = "English")
        => Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            VersionId,
            Now).Value;

    private void GivenStoredRow(Translation translation)
    {
        _storedRow = translation;
        _translationRepository.GetByIdAsync(Arg.Any<TranslationId>(), Arg.Any<CancellationToken>())
            .Returns(Maybe<Translation>.From(translation));
    }

    // Mirrors what the write just persisted, because the handler reads the response back through the
    // read model.
    private void GivenReadBack(
        Translation translation, string translatedText, TranslationStatus status = TranslationStatus.Draft)
        => _readModels.Add(new TranslationReadModel(
            translation.Id,
            translation.FragmentKey.FileId,
            translation.FragmentKey.GossipId,
            translation.Source.Text,
            translation.Source.ArgsOrder,
            translation.Source.ArgsId,
            translatedText,
            translation.PreviousSourceText,
            CurrentTranslator,
            null,
            status,
            translation.IntroducedInVersion,
            translation.LastSourceChangeInVersion,
            translation.RemovedInVersion,
            translation.CreatedAt,
            Now)
        {
            SubmittedBy = new TranslatorReadModel(
                CurrentTranslator, default, SubmitterName, null, Now)
        });

    private static TranslationSaveBudgetSettings SmallBudget(int saveLimit, int overwriteLimit)
        => new()
        {
            SaveLimit = saveLimit,
            SaveAlertThreshold = saveLimit,
            OverwriteLimit = overwriteLimit,
            OverwriteAlertThreshold = overwriteLimit
        };

    private Translation Translated(TranslationSeed seed)
    {
        Translation row = Untranslated();
        TranslationProposalSeed.Propose(row, "Stary polski", CurrentTranslator, Now);
        if (seed is TranslationSeed.Approved)
        {
            TranslationProposalSeed.ApproveWaiting(row, CurrentTranslator, Now.AddHours(1));
        }

        return row;
    }

    private List<CapturingLoggerFactory.LogEntry> BudgetEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.TranslationSaveBudgetWarning)
            .ToList();

    private List<CapturingLoggerFactory.LogEntry> OverwriteEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.TranslationOverwritten)
            .ToList();

    private List<CapturingLoggerFactory.LogEntry> SavedEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == EventIds.TranslationSaved)
            .ToList();

    public enum TranslationSeed
    {
        Draft,
        Approved
    }

    public enum RejectedBeforeTheSave
    {
        InvalidText,
        UnknownRow,
        RemovedRow,
        NothingToTranslate,
        PlaceholderMismatch,
        StaleText,
        NoTextTag
    }
}

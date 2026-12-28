using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Translations;

public sealed class ApproveTranslationHandlerTests
{
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Created = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Saved = new(2026, 6, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly GameVersionId VersionId = GameVersionId.Create();
    private static readonly TranslatorId Submitter = TranslatorId.Create();
    private static readonly TranslatorId Approver = TranslatorId.Create();

    // The provisioner and the rebuild scheduler are internal, which NSubstitute cannot proxy, so each
    // gets a hand-written double.
    private readonly ITranslationRepository _translationRepository = Substitute.For<ITranslationRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly List<string> _callOrder = [];
    private readonly RecordingScheduler _rebuildScheduler;

    private StubTranslatorProvisioner _provisioner = new(Result.Success(Approver));

    public ApproveTranslationHandlerTests()
    {
        _rebuildScheduler = new RecordingScheduler(_callOrder);
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add(nameof(IUnitOfWork.SaveChangesInTransactionAsync)));
        _translationRepository.GetProposalAsync(Arg.Any<TranslationId>(), Arg.Any<TranslationProposalId>(), Arg.Any<CancellationToken>())
            .Returns(Maybe<TranslationProposal>.None);
    }

    private ApproveTranslation.Handler CreateHandler(IApplicationReadDbContext? readDbContext = null)
        => new(
            new ApproveTranslation.Validator(),
            _translationRepository,
            _unitOfWork,
            _provisioner,
            readDbContext ?? new FakeReadDbContext([]),
            new FakeTimeProvider(Now),
            _rebuildScheduler);

    private static Translation Untranslated(int gossipId = 1, string source = "English")
        => Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            VersionId,
            Created).Value;

    private void GivenStoredRow(Translation translation)
        => _translationRepository.GetByIdAsync(Arg.Any<TranslationId>(), Arg.Any<CancellationToken>())
            .Returns(Maybe<Translation>.From(translation));

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Handle_WithAMissingValue_ShouldReturnValidationError(bool noId, bool noProposal, bool noTime)
    {
        // Arrange
        ApproveTranslation.Command command = new(
            noId ? TranslationId.Empty : TranslationId.Create(),
            noProposal ? TranslationProposalId.Empty : TranslationProposalId.Create(),
            noTime ? default : Saved);

        // Act
        Result result = await CreateHandler().Handle(command, CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenProvisioningFails_ShouldReturnFailureAndNotPersist()
    {
        // Arrange: a token without a usable subject must never be credited.
        Translation row = Untranslated();
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, "Polski", Submitter, Saved);
        GivenStoredRow(row);
        _provisioner = new StubTranslatorProvisioner(Result.Failure<TranslatorId>(new Error(
            "Translators.Unauthenticated", "no subject", TypeOfError.Forbidden)));

        // Act
        Result result = await CreateHandler().Handle(Approve(row, waiting), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translators.Unauthenticated");
        row.Status.ShouldBe(TranslationStatus.Draft);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenRowUnknown_ShouldReturnNotFound()
    {
        // Arrange
        _translationRepository.GetByIdAsync(Arg.Any<TranslationId>(), Arg.Any<CancellationToken>())
            .Returns(Maybe<Translation>.None);

        // Act
        Result result = await CreateHandler().Handle(
            new ApproveTranslation.Command(TranslationId.Create(), TranslationProposalId.Create(), Saved), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.NotFound");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenRowHasNoTranslation_ShouldReturnTheNoPolishErrorAndNotPersist()
    {
        // Arrange: an untranslated row has no Polish to publish (spec 0001).
        Translation row = Untranslated();
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(
            new ApproveTranslation.Command(row.Id, TranslationProposalId.Create(), row.UpdatedAt), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.CannotApproveWithoutTranslation");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenRowRemoved_ShouldReturnRemovedErrorAndNotPersist()
    {
        // Arrange: a soft-removed row is excluded from the distributed file (spec 0001).
        Translation row = Untranslated();
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, "Polski", Submitter, Saved);
        row.MarkRemoved(VersionId, Saved.AddHours(1));
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(Approve(row, waiting), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.CannotApproveRemoved");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_ATextWithAnotherMarkerCountThanTheEnglish_ShouldReturnTheSavesErrorAndNotPersist()
    {
        // Arrange: an import added a marker under a text that was live (#1524).
        Translation row = Untranslated(source: "Hello");
        TranslationProposal live = TranslationProposalSeed.ProposeAndApprove(row, "Witaj", Submitter, Approver, Saved, Saved.AddHours(1));
        row.ApplySourceChange(
            TranslationSource.Create("Hello, <--DO_NOT_TOUCH!-->", null, null).Value, VersionId, Saved.AddHours(2));
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(Approve(row, live), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        row.Status.ShouldBe(TranslationStatus.NeedsReview);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_TheWaitingProposal_ShouldMakeItLivePersistAndRebuild()
    {
        // Arrange
        Translation row = Untranslated();
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, "Witaj", Submitter, Saved);
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(Approve(row, waiting), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.ApprovedById.ShouldBe(Approver);
        row.LiveProposalId.ShouldBe(waiting.Id);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        await _unitOfWork.Received(1).SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_OnSuccess_ShouldScheduleTheRebuildAfterTheCommit()
    {
        // Arrange: signalled before the commit, a zero-debounce rebuild could miss its own trigger and
        // leave the artifact stale (ADR-0021 §1). The return value cannot show order, hence the call log.
        Translation row = Untranslated();
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, "Witaj", Submitter, Saved);
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(Approve(row, waiting), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _callOrder.ShouldBe([nameof(IUnitOfWork.SaveChangesInTransactionAsync), nameof(ITranslationFileRebuildScheduler.Schedule)]);
    }

    [Fact]
    public async Task Handle_TheLiveTextOfANeedsReviewRow_ShouldInsertTheApprovedCopyAndRebuild()
    {
        // Arrange
        Translation row = Untranslated(source: "Old English");
        TranslationProposal live = TranslationProposalSeed.ProposeAndApprove(row, "Stary polski", Submitter, Approver, Saved, Saved.AddHours(1));
        row.ApplySourceChange(TranslationSource.Create("New English", null, null).Value, VersionId, Saved.AddHours(2));
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(Approve(row, live), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.Status.ShouldBe(TranslationStatus.Approved);
        row.PreviousSourceText.ShouldBeNull();
        TranslationProposal copy = row.LiveProposal.ShouldNotBeNull();
        copy.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        copy.CopiedFromProposalId.ShouldBe(live.Id);
        row.LiveProposalId.ShouldBe(copy.Id);
        _rebuildScheduler.ScheduleCount.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_AnOlderApprovedProposal_ShouldPutACopyOfItBackAndRebuild()
    {
        // Arrange: the row's load does not bring the older proposal, so the handler reads it (ADR-0078 §2).
        Translation row = Untranslated();
        TranslationProposal older = TranslationProposalSeed.ProposeAndApprove(row, "Stary", Submitter, Approver, Saved, Saved.AddHours(1));
        TranslationProposalSeed.ProposeAndApprove(row, "Nowy", Submitter, Approver, Saved.AddHours(2), Saved.AddHours(3));
        GivenStoredRow(row);
        _translationRepository.GetProposalAsync(row.Id, older.Id, Arg.Any<CancellationToken>())
            .Returns(Maybe<TranslationProposal>.From(older));

        // Act
        Result result = await CreateHandler().Handle(Approve(row, older), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        row.TranslatedText.ShouldBe("Stary");
        TranslationProposal copy = row.LiveProposal.ShouldNotBeNull();
        copy.Origin.ShouldBe(TranslationProposalOrigin.OlderVersionPutBack);
        copy.CopiedFromProposalId.ShouldBe(older.Id);
        _callOrder.ShouldBe([nameof(IUnitOfWork.SaveChangesInTransactionAsync), nameof(ITranslationFileRebuildScheduler.Schedule)]);
    }

    [Fact]
    public async Task Handle_AProposalTheRowDoesNotHave_ShouldReturnConflictAndNotPersist()
    {
        // Arrange
        Translation row = Untranslated();
        TranslationProposalSeed.ProposeAndApprove(row, "Nowy", Submitter, Approver, Saved, Saved.AddHours(1));
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(
            new ApproveTranslation.Command(row.Id, TranslationProposalId.Create(), row.UpdatedAt), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.StaleProposal");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_WhenAFaultHidesTheCommit_ShouldAskWhetherTheRowsLivePointerMoved(bool approveAgain)
    {
        // Arrange: the check runs only when the commit's outcome is unknown. It must look for this write's new
        // live proposal, because a plain retry would insert an approved-again copy a second time.
        Translation row = Untranslated(source: "Old English");
        TranslationProposal named;
        if (approveAgain)
        {
            named = TranslationProposalSeed.ProposeAndApprove(row, "Stary polski", Submitter, Approver, Saved, Saved.AddHours(1));
            row.ApplySourceChange(TranslationSource.Create("New English", null, null).Value, VersionId, Saved.AddHours(2));
        }
        else
        {
            named = TranslationProposalSeed.Propose(row, "Witaj", Submitter, Saved);
        }

        GivenStoredRow(row);
        List<TranslationReadModel> stored = [ReadModelOf(row)];
        Func<CancellationToken, Task<bool>>? verify = null;
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(
                Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(call => verify = call.ArgAt<Func<CancellationToken, Task<bool>>>(0));
        IApplicationReadDbContext readDbContext = Substitute.For<IApplicationReadDbContext>();
        readDbContext.Translations.Returns(_ => new FakeReadDbContext(stored).Translations);
        await CreateHandler(readDbContext).Handle(Approve(row, named), CancellationToken.None);

        // Act
        bool beforeTheCommit = await verify.ShouldNotBeNull()(CancellationToken.None);
        stored[0] = ReadModelOf(row);
        bool afterTheCommit = await verify(CancellationToken.None);

        // Assert
        beforeTheCommit.ShouldBeFalse();
        afterTheCommit.ShouldBeTrue();

        static TranslationReadModel ReadModelOf(Translation translation) =>
            new(
                translation.Id,
                translation.FragmentKey.FileId,
                translation.FragmentKey.GossipId,
                translation.Source.Text,
                translation.Source.ArgsOrder,
                translation.Source.ArgsId,
                translation.TranslatedText,
                translation.PreviousSourceText,
                translation.SubmittedById,
                translation.ApprovedById,
                translation.Status,
                translation.IntroducedInVersion,
                translation.LastSourceChangeInVersion,
                translation.RemovedInVersion,
                translation.CreatedAt,
                translation.UpdatedAt)
            {
                WaitingProposalId = translation.WaitingProposalId,
                LiveProposalId = translation.LiveProposalId
            };
    }

    [Fact]
    public async Task Handle_FromAPageLoadedBeforeTheRowChanged_ShouldReturnConflictAndNotPersist()
    {
        // Arrange
        Translation row = Untranslated();
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, "Witaj", Submitter, Saved);
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(
            new ApproveTranslation.Command(row.Id, waiting.Id, Created), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationEntity.StaleProposal");
        result.Error.Type.ShouldBe(TypeOfError.Conflict);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_ARepeatThatAlreadyTookEffect_ShouldSucceedWithoutSavingAndScheduleTheRebuildAgain()
    {
        // Arrange: the website retried after the first answer was lost (spec 0014, "Retries").
        Translation row = Untranslated();
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, "Witaj", Submitter, Saved);
        DateTimeOffset pageShowed = row.UpdatedAt;
        TranslationProposalSeed.ApproveWaiting(row, Approver, Saved.AddHours(1));
        GivenStoredRow(row);

        // Act
        Result result = await CreateHandler().Handle(
            new ApproveTranslation.Command(row.Id, waiting.Id, pageShowed), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(1);
    }

    private static ApproveTranslation.Command Approve(Translation row, TranslationProposal proposal)
        => new(row.Id, proposal.Id, row.UpdatedAt);

    private sealed class RecordingScheduler : ITranslationFileRebuildScheduler
    {
        private readonly List<string> _callOrder;

        public RecordingScheduler(List<string> callOrder)
        {
            _callOrder = callOrder;
        }

        public int ScheduleCount { get; private set; }

        public void Schedule(string language)
        {
            ScheduleCount++;
            _callOrder.Add(nameof(ITranslationFileRebuildScheduler.Schedule));
        }
    }
}

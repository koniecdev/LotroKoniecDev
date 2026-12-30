using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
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

public sealed class BulkApproveTranslationsHandlerTests
{
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Created = new(2026, 6, 12, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Saved = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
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

    public BulkApproveTranslationsHandlerTests()
    {
        _rebuildScheduler = new RecordingScheduler(_callOrder);
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add(nameof(IUnitOfWork.SaveChangesInTransactionAsync)));
    }

    private BulkApproveTranslations.Handler CreateHandler(IApplicationReadDbContext? readDbContext = null)
        => new(
            new BulkApproveTranslations.Validator(),
            _translationRepository,
            _unitOfWork,
            _provisioner,
            readDbContext ?? new FakeReadDbContext([]),
            new FakeTimeProvider(Now),
            _rebuildScheduler);

    private void GivenStoredRows(params Translation[] rows)
        => _translationRepository.GetByIdsAsync(Arg.Any<IReadOnlyList<TranslationId>>(), Arg.Any<CancellationToken>())
            .Returns(rows);

    private static BulkApproveTranslations.Command CommandFor(params BulkApproveTranslations.Item[] items)
        => new(items);

    /// <summary>The item a list that showed the row as it is now would post.</summary>
    private static BulkApproveTranslations.Item ItemFor(Translation row, TranslationProposal proposal)
        => new(row.Id, proposal.Id, row.UpdatedAt);

    private (Translation Row, TranslationProposal Waiting) Draft(int gossipId, string polish = "Polski")
    {
        Translation row = Untranslated(gossipId);
        TranslationProposal waiting = TranslationProposalSeed.Propose(row, polish, Submitter, Saved);
        return (row, waiting);
    }

    private (Translation Row, TranslationProposal Live) NeedsReview(int gossipId, string polish = "Stary polski")
    {
        Translation row = Untranslated(gossipId, source: "Old English");
        TranslationProposal live = TranslationProposalSeed.ProposeAndApprove(row, polish, Submitter, Approver, Saved, Saved.AddHours(1));
        row.ApplySourceChange(TranslationSource.Create("New English", null, null).Value, VersionId, Saved.AddHours(2));
        return (row, live);
    }

    private static Translation Untranslated(int gossipId, string source = "English")
        => Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            VersionId,
            Created).Value;

    [Fact]
    public async Task Handle_WhenItemsEmpty_ShouldReturnValidationErrorAndNotPersist()
    {
        // Act
        Result<BulkApproveTranslationsResponse> result =
            await CreateHandler().Handle(CommandFor(), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WhenMoreThanOneHundredItems_ShouldReturnValidationError()
    {
        // Arrange: the cap is the list's largest page size.
        BulkApproveTranslations.Item[] items = [.. Enumerable.Range(0, BulkApproveTranslationsRequest.MaxItems + 1)
            .Select(_ => new BulkApproveTranslations.Item(TranslationId.Create(), TranslationProposalId.Create(), Saved))];

        // Act
        Result<BulkApproveTranslationsResponse> result =
            await CreateHandler().Handle(CommandFor(items), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTooManyItemsAreAllEmpty_ShouldNameOnlyTheLimit()
    {
        // Arrange
        BulkApproveTranslations.Item empty = new(TranslationId.Empty, TranslationProposalId.Empty, default);

        // Act
        Result<BulkApproveTranslationsResponse> result = await CreateHandler().Handle(
            CommandFor([.. Enumerable.Repeat(empty, BulkApproveTranslationsRequest.MaxItems + 1)]), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Message.ShouldBe("A bulk approve carries at most 100 translations.");
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Handle_WhenAnItemMissesAValue_ShouldReturnValidationError(bool noId, bool noProposal, bool noTime)
    {
        // Arrange
        BulkApproveTranslations.Item incomplete = new(
            noId ? TranslationId.Empty : TranslationId.Create(),
            noProposal ? TranslationProposalId.Empty : TranslationProposalId.Create(),
            noTime ? default : Saved);

        // Act
        Result<BulkApproveTranslationsResponse> result =
            await CreateHandler().Handle(CommandFor(incomplete), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translations.Validation");
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenProvisioningFails_ShouldReturnFailureAndNotPersist()
    {
        // Arrange: a token without a usable subject must never be credited, so the whole batch fails.
        (Translation row, TranslationProposal waiting) = Draft(1);
        GivenStoredRows(row);
        _provisioner = new StubTranslatorProvisioner(Result.Failure<TranslatorId>(new Error(
            "Translators.Unauthenticated", "no subject", TypeOfError.Forbidden)));

        // Act
        Result<BulkApproveTranslationsResponse> result =
            await CreateHandler().Handle(CommandFor(ItemFor(row, waiting)), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Translators.Unauthenticated");
        row.Status.ShouldBe(TranslationStatus.Draft);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WithMixedBatch_ShouldApproveOnlyWhatItMayTakeSkipTheRestPersistOnceAndRebuildOnce()
    {
        // Arrange: a waiting proposal and the live text of a NeedsReview row are approvable; a removed row, a
        // row that changed after the list was loaded and an unknown row are not.
        (Translation draft, TranslationProposal draftWaiting) = Draft(1, "Witaj");
        (Translation needsReview, TranslationProposal needsReviewLive) = NeedsReview(2, "Stary");
        (Translation removed, TranslationProposal removedWaiting) = Draft(3, "Gamma");
        BulkApproveTranslations.Item removedItem = ItemFor(removed, removedWaiting);
        removed.MarkRemoved(VersionId, Saved.AddHours(3));
        (Translation changed, TranslationProposal changedWaiting) = Draft(4, "Delta");
        BulkApproveTranslations.Item staleItem = ItemFor(changed, changedWaiting);
        TranslationProposalSeed.Propose(changed, "Nowsza delta", Submitter, Saved.AddHours(4));
        GivenStoredRows(draft, needsReview, removed, changed);
        BulkApproveTranslations.Item unknownItem = new(TranslationId.Create(), TranslationProposalId.Create(), Saved);

        // Act
        Result<BulkApproveTranslationsResponse> result = await CreateHandler().Handle(
            CommandFor(ItemFor(draft, draftWaiting), ItemFor(needsReview, needsReviewLive), removedItem, staleItem, unknownItem),
            CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Requested.ShouldBe(5);
        result.Value.Approved.ShouldBe(2);
        result.Value.Skipped.ShouldBe(3);
        draft.Status.ShouldBe(TranslationStatus.Approved);
        draft.ApprovedById.ShouldBe(Approver);
        needsReview.Status.ShouldBe(TranslationStatus.Approved);
        needsReview.PreviousSourceText.ShouldBeNull();
        needsReview.LiveProposal.ShouldNotBeNull().Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        draft.LiveProposal.ShouldBeSameAs(draftWaiting);
        removed.Status.ShouldBe(TranslationStatus.Draft);
        changed.Status.ShouldBe(TranslationStatus.Draft);
        await _unitOfWork.Received(1).SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_WhenAFaultHidesTheCommit_ShouldAskWhetherAnApprovedRowsLivePointerMoved(bool approveAgain)
    {
        // Arrange: one transaction, so one approved row tells whether the commit landed. After an approval
        // again the check must look for the copy, never the named proposal, which was live already.
        (Translation row, TranslationProposal named) = approveAgain ? NeedsReview(1) : Draft(1);
        GivenStoredRows(row);
        List<TranslationReadModel> stored = [ReadModelOf(row)];
        Func<CancellationToken, Task<bool>>? verify = null;
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(
                Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(call => verify = call.ArgAt<Func<CancellationToken, Task<bool>>>(0));
        IApplicationReadDbContext readDbContext = Substitute.For<IApplicationReadDbContext>();
        readDbContext.Translations.Returns(_ => new FakeReadDbContext(stored).Translations);
        await CreateHandler(readDbContext).Handle(CommandFor(ItemFor(row, named)), CancellationToken.None);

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
    public async Task Handle_WhenNoItemIsApprovable_ShouldReturnZeroApprovedAndNeitherPersistNorRebuild()
    {
        // Arrange: an approved row's live text is not approved again, and its approver stays.
        (Translation approved, TranslationProposal live) = Draft(1, "Zatwierdzony");
        TranslationProposalSeed.ApproveWaiting(approved, Submitter, Saved.AddHours(1));
        GivenStoredRows(approved);

        // Act
        Result<BulkApproveTranslationsResponse> result =
            await CreateHandler().Handle(CommandFor(ItemFor(approved, live)), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Requested.ShouldBe(1);
        result.Value.Approved.ShouldBe(0);
        result.Value.Skipped.ShouldBe(1);
        approved.ApprovedById.ShouldBe(Submitter);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(0);
    }

    [Fact]
    public async Task Handle_WithTextsWithAnotherMarkerCountThanTheEnglish_ShouldSkipAndCountThemAndApproveTheRest()
    {
        // Arrange: an import added a marker under a waiting text and under a live one (#1524).
        TranslationSource withAMarker = TranslationSource.Create("Hello, <--DO_NOT_TOUCH!-->", null, null).Value;
        (Translation draft, TranslationProposal draftWaiting) = Draft(1, "Witaj");
        draft.ApplySourceChange(withAMarker, VersionId, Saved.AddHours(1));
        (Translation needsReview, TranslationProposal needsReviewLive) = NeedsReview(2, "Stary");
        needsReview.ApplySourceChange(withAMarker, VersionId, Saved.AddHours(3));
        (Translation fitting, TranslationProposal fittingWaiting) = Draft(3, "Gamma");
        GivenStoredRows(draft, needsReview, fitting);

        // Act
        Result<BulkApproveTranslationsResponse> result = await CreateHandler().Handle(
            CommandFor(ItemFor(draft, draftWaiting), ItemFor(needsReview, needsReviewLive), ItemFor(fitting, fittingWaiting)),
            CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new BulkApproveTranslationsResponse(Requested: 3, Approved: 1, Skipped: 2));
        draft.Status.ShouldBe(TranslationStatus.NeedsReview);
        needsReview.Status.ShouldBe(TranslationStatus.NeedsReview);
        needsReview.LiveProposal.ShouldBeSameAs(needsReviewLive);
        fitting.Status.ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public async Task Handle_ARetryWhoseFirstAttemptTookEffect_ShouldSkipAndCountItsRowsAndScheduleTheRebuildAgain()
    {
        // Arrange: a repeat that already took effect changes nothing, so it is skipped (spec 0014, "Retries").
        // The first attempt's process may have stopped before its rebuild ran, so the rebuild comes again.
        (Translation row, TranslationProposal waiting) = Draft(1, "Witaj");
        BulkApproveTranslations.Item firstAttempt = ItemFor(row, waiting);
        TranslationProposalSeed.ApproveWaiting(row, Approver, Saved.AddHours(1));
        GivenStoredRows(row);

        // Act
        Result<BulkApproveTranslationsResponse> result =
            await CreateHandler().Handle(CommandFor(firstAttempt), CancellationToken.None);

        // Assert
        result.Value.Approved.ShouldBe(0);
        result.Value.Skipped.ShouldBe(1);
        await _unitOfWork.DidNotReceive().SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
        _rebuildScheduler.ScheduleCount.ShouldBe(1);
    }

    [Fact]
    public async Task Handle_WithTheSameRowTwice_ShouldCountTheRowOnceAndUseTheFirstItem()
    {
        // Arrange
        (Translation draft, TranslationProposal waiting) = Draft(1, "Witaj");
        GivenStoredRows(draft);

        // Act
        Result<BulkApproveTranslationsResponse> result = await CreateHandler().Handle(
            CommandFor(ItemFor(draft, waiting), new BulkApproveTranslations.Item(draft.Id, TranslationProposalId.Create(), Saved)),
            CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Requested.ShouldBe(1);
        result.Value.Approved.ShouldBe(1);
        result.Value.Skipped.ShouldBe(0);
        waiting.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
    }

    [Fact]
    public async Task Handle_OnSuccess_ShouldScheduleTheRebuildAfterTheCommit()
    {
        // Arrange: the signal must follow the save, or a zero-debounce rebuild could miss its own
        // trigger (ADR-0021 §1). The return value cannot show order, hence the call log.
        (Translation draft, TranslationProposal waiting) = Draft(1, "Witaj");
        GivenStoredRows(draft);

        // Act
        Result<BulkApproveTranslationsResponse> result =
            await CreateHandler().Handle(CommandFor(ItemFor(draft, waiting)), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _callOrder.ShouldBe([nameof(IUnitOfWork.SaveChangesInTransactionAsync), nameof(ITranslationFileRebuildScheduler.Schedule)]);
    }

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

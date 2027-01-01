using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Translations;

/// <summary>
/// The home page numbers after a send-back (#1954): the signal comes after the commit, on a repeat too, and never
/// for a refused one. The answers of both endpoints are in the integration suite.
/// </summary>
public sealed class RejectTranslationProposalHandlerTests
{
    private const string Commit = nameof(IUnitOfWork.SaveChangesInTransactionAsync);
    private const string Refresh = nameof(IPublicProgressRefreshScheduler.ScheduleRefresh);
    private static readonly DateTimeOffset Saved = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly TranslatorId Author = TranslatorId.Create();
    private static readonly TranslatorId Reviewer = TranslatorId.Create();

    private readonly ITranslationRepository _translationRepository = Substitute.For<ITranslationRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly List<string> _callOrder = [];
    private StubTranslatorProvisioner _provisioner = new(Result.Success(Reviewer));

    [Fact]
    public async Task Handle_ASendBack_ShouldRefreshTheHomePageAfterTheCommit()
    {
        // Arrange
        Translation row = Waiting();

        // Act
        Result result = await HandleAsync(row, row.WaitingProposalId!.Value);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _callOrder.ShouldBe([Commit, Refresh]);
    }

    [Fact]
    public async Task Handle_ARepeat_ShouldRefreshTheHomePageAndSaveNothing()
    {
        // Arrange: the first attempt may have committed and failed before its signal.
        Translation row = Waiting();
        TranslationProposal sentBack = row.WaitingProposal!;
        row.Reject(sentBack.Id, TranslationRejectionReason.Create("Termin").Value, Reviewer, Now);
        _translationRepository.GetProposalAsync(row.Id, sentBack.Id, Arg.Any<CancellationToken>())
            .Returns(Maybe<TranslationProposal>.From(sentBack));

        // Act
        Result result = await HandleAsync(row, sentBack.Id);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _callOrder.ShouldBe([Refresh]);
    }

    [Fact]
    public async Task Handle_ARefusedSendBack_ShouldRefreshNothing()
    {
        // Arrange
        Translation row = Waiting();
        _translationRepository.GetProposalAsync(row.Id, Arg.Any<TranslationProposalId>(), Arg.Any<CancellationToken>())
            .Returns(Maybe<TranslationProposal>.None);

        // Act
        Result result = await HandleAsync(row, TranslationProposalId.Create());

        // Assert
        result.IsFailure.ShouldBeTrue();
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenProvisioningFails_ShouldFailAndChangeNothing()
    {
        // Arrange
        Translation row = Waiting();
        _provisioner = new StubTranslatorProvisioner(Result.Failure<TranslatorId>(new Error(
            "Translators.Unauthenticated", "no subject", TypeOfError.Forbidden)));

        // Act
        Result result = await HandleAsync(row, row.WaitingProposalId!.Value);

        // Assert
        result.Error.Code.ShouldBe("Translators.Unauthenticated");
        row.WaitingProposalId.ShouldNotBeNull();
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleBulk_ABatchWithOneSendBack_ShouldRefreshTheHomePageOnceAfterTheCommit()
    {
        // Arrange
        Translation first = Waiting();
        Translation second = Waiting();
        Translation own = Waiting(Reviewer);

        // Act
        Result<BulkRejectTranslationProposalsResponse> result = await HandleBulkAsync(
            (first, first.WaitingProposalId!.Value), (second, second.WaitingProposalId!.Value), (own, own.WaitingProposalId!.Value));

        // Assert
        result.Value.ShouldBe(new BulkRejectTranslationProposalsResponse(Requested: 3, Rejected: 2, Skipped: 1, SkippedOwn: 1));
        _callOrder.ShouldBe([Commit, Refresh]);
    }

    [Fact]
    public async Task HandleBulk_ABatchOfRepeats_ShouldRefreshTheHomePageAndSaveNothing()
    {
        // Arrange
        Translation row = Waiting();
        TranslationProposalId sentBack = row.WaitingProposalId!.Value;
        row.Reject(sentBack, TranslationRejectionReason.Create("Termin").Value, Reviewer, Now);

        // Act
        Result<BulkRejectTranslationProposalsResponse> result = await HandleBulkAsync((row, sentBack));

        // Assert
        result.Value.ShouldBe(new BulkRejectTranslationProposalsResponse(Requested: 1, Rejected: 0, Skipped: 1, SkippedOwn: 0));
        _callOrder.ShouldBe([Refresh]);
    }

    [Fact]
    public async Task HandleBulk_ABatchThatSendsNothingBack_ShouldRefreshNothing()
    {
        // Arrange
        Translation row = Waiting();

        // Act
        Result<BulkRejectTranslationProposalsResponse> result = await HandleBulkAsync((row, TranslationProposalId.Create()));

        // Assert
        result.Value.Rejected.ShouldBe(0);
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleBulk_WhenProvisioningFails_ShouldFailAndChangeNothing()
    {
        // Arrange
        Translation row = Waiting();
        _provisioner = new StubTranslatorProvisioner(Result.Failure<TranslatorId>(new Error(
            "Translators.Unauthenticated", "no subject", TypeOfError.Forbidden)));

        // Act
        Result<BulkRejectTranslationProposalsResponse> result = await HandleBulkAsync((row, row.WaitingProposalId!.Value));

        // Assert
        result.Error.Code.ShouldBe("Translators.Unauthenticated");
        row.WaitingProposalId.ShouldNotBeNull();
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task HandleBulk_TooManyEmptyItems_ShouldNameOnlyTheLimit()
    {
        // Arrange: the items are read only when there are not too many of them.
        BulkRejectTranslationProposals.Item empty = new(TranslationId.Empty, TranslationProposalId.Empty, null);

        // Act
        Result<BulkRejectTranslationProposalsResponse> result = await CreateBulkHandler().Handle(
            new BulkRejectTranslationProposals.Command(
                [.. Enumerable.Repeat(empty, BulkRejectTranslationProposalsRequest.MaxItems + 1)]),
            CancellationToken.None);

        // Assert
        result.Error.Message.ShouldBe("A bulk reject carries at most 100 translations.");
    }

    public RejectTranslationProposalHandlerTests()
    {
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesInTransactionAsync(
                Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add(Commit));
    }

    private static Translation Waiting(TranslatorId? author = null)
    {
        Translation row = Translation.Create(
            FragmentKey.Create(620756992, 1).Value,
            TranslationSource.Create("High Elf", null, null).Value,
            GameVersionId.Create(),
            Saved).Value;
        TranslationProposalSeed.Propose(row, "Wysoki elf", author ?? Author, Saved);
        return row;
    }

    private async Task<Result> HandleAsync(Translation row, TranslationProposalId proposalId)
    {
        _translationRepository.GetByIdAsync(row.Id, Arg.Any<CancellationToken>()).Returns(Maybe<Translation>.From(row));
        RejectTranslationProposal.Handler handler = new(
            new RejectTranslationProposal.Validator(),
            _translationRepository,
            _unitOfWork,
            _provisioner,
            new FakeReadDbContext([]),
            new FakeTimeProvider(Now),
            new RecordingProgressRefreshScheduler(_callOrder));

        return await handler.Handle(
            new RejectTranslationProposal.Command(row.Id, proposalId, "Termin"), CancellationToken.None);
    }

    private async Task<Result<BulkRejectTranslationProposalsResponse>> HandleBulkAsync(
        params (Translation Row, TranslationProposalId ProposalId)[] items)
    {
        _translationRepository.GetByIdsAsync(Arg.Any<IReadOnlyList<TranslationId>>(), Arg.Any<CancellationToken>())
            .Returns([.. items.Select(item => item.Row)]);

        return await CreateBulkHandler().Handle(
            new BulkRejectTranslationProposals.Command(
                [.. items.Select(item => new BulkRejectTranslationProposals.Item(item.Row.Id, item.ProposalId, "Termin"))]),
            CancellationToken.None);
    }

    private BulkRejectTranslationProposals.Handler CreateBulkHandler() => new(
        new BulkRejectTranslationProposals.Validator(),
        _translationRepository,
        _unitOfWork,
        _provisioner,
        new FakeReadDbContext([]),
        new FakeTimeProvider(Now),
        new RecordingProgressRefreshScheduler(_callOrder));
}

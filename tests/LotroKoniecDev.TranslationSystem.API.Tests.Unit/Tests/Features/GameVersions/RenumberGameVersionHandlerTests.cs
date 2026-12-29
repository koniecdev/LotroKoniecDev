using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.GameVersions;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.GameVersions;

public sealed class RenumberGameVersionHandlerTests
{
    private static readonly DateTimeOffset DetectedAt = new(2026, 6, 12, 12, 0, 0, TimeSpan.Zero);

    private readonly IGameVersionRepository _gameVersionRepository = Substitute.For<IGameVersionRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly List<string> _callOrder = [];

    [Theory]
    [InlineData("  ", "GameVersions.Validation")]
    [InlineData("999999999999", "GameVersions.Validation")]
    [InlineData("banana", "GameVersionEntity.LotroNotationVersion.InvalidFormat")]
    [InlineData("49.2.0.0", "GameVersionEntity.LotroNotationVersion.MoreSegmentsThanAllowed")]
    public async Task Handle_WhenTheNumberIsNotAVersion_ShouldReturnFailureAndNotSave(string number, string expectedCode)
    {
        // Arrange
        GameVersion mistyped = Registered("50", day: 1);
        GivenRegistry(mistyped);

        // Act
        Result<GameVersionResponse> result = await CreateHandler().Handle(
            new RenumberGameVersion.Command(mistyped.Id, number), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(expectedCode);
        mistyped.LotroNotationVersion.Value.ShouldBe("50");
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenIdEmpty_ShouldReturnValidationError()
    {
        // Act
        Result<GameVersionResponse> result = await CreateHandler().Handle(
            new RenumberGameVersion.Command(GameVersionId.Empty, "49.2"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GameVersions.Validation");
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenVersionNotFound_ShouldReturnNotFound()
    {
        // Arrange
        GameVersionId id = GameVersionId.Create();
        _gameVersionRepository.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Maybe<GameVersion>.None);

        // Act
        Result<GameVersionResponse> result = await CreateHandler().Handle(
            new RenumberGameVersion.Command(id, "49.2"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.NotFound(id));
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheNumberBreaksTheOrder_ShouldReturnFailureAndNotSave()
    {
        // Arrange
        GameVersion earlier = Registered("48.7", day: 0);
        GameVersion mistyped = Registered("50", day: 1);
        GivenRegistry(mistyped, earlier);

        // Act
        Result<GameVersionResponse> result = await CreateHandler().Handle(
            new RenumberGameVersion.Command(mistyped.Id, "48.2"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GameVersionEntity.NotHigherThanEarlierVersions");
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        _callOrder.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_WhenTheNumberFits_ShouldSaveAndReturnTheVersionWithItsNewNumber()
    {
        // Arrange
        GameVersion earlier = Registered("48.7", day: 0);
        GameVersion mistyped = Registered("50", day: 1);
        mistyped.MarkAsProcessed();
        GivenRegistry(mistyped, earlier);

        // Act
        Result<GameVersionResponse> result = await CreateHandler().Handle(
            new RenumberGameVersion.Command(mistyped.Id, " 49.2.0 "), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeEquivalentTo(new GameVersionResponse(
            mistyped.Id, "49.2", DetectedAt.AddDays(1), GameVersionStatus.Processed));
        // The response comes from the in-memory aggregate, so only the save call proves persistence.
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("49.2")]
    [InlineData("50")]
    public async Task Handle_OnSuccess_ShouldScheduleOneCountOfTheHomePageNumbersAfterTheSave(string number)
    {
        // Arrange: the number the version already has is a success too. The runbook sends it again to repair
        // the home page numbers after a failed count.
        GameVersion corrected = Registered("50", day: 1);
        GivenRegistry(corrected);
        _unitOfWork.When(unitOfWork => unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()))
            .Do(_ => _callOrder.Add(nameof(IUnitOfWork.SaveChangesAsync)));

        // Act
        Result<GameVersionResponse> result = await CreateHandler().Handle(
            new RenumberGameVersion.Command(corrected.Id, number), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _callOrder.ShouldBe([nameof(IUnitOfWork.SaveChangesAsync), nameof(IPublicProgressRefreshScheduler.ScheduleRefresh)]);
    }

    private RenumberGameVersion.Handler CreateHandler()
        => new(
            new RenumberGameVersion.Validator(),
            _gameVersionRepository,
            _unitOfWork,
            new RecordingProgressRefreshScheduler(_callOrder));

    private void GivenRegistry(GameVersion corrected, params GameVersion[] others)
    {
        _gameVersionRepository.GetByIdAsync(corrected.Id, Arg.Any<CancellationToken>())
            .Returns(Maybe<GameVersion>.From(corrected));
        _gameVersionRepository.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns([corrected, .. others]);
    }

    private static GameVersion Registered(string version, int day)
        => GameVersion.Create(LotroNotationVersion.Create(version).Value, DetectedAt.AddDays(day), []).Value;
}

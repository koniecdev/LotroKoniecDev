using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.GameVersionAggregate;

public sealed class GameVersionTests
{
    private static readonly DateTimeOffset DetectedAt = new(2026, 6, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_WithValidVersion_ShouldSucceedAsUnprocessed()
    {
        // Arrange
        LotroNotationVersion version = LotroNotationVersion.Create("47.1.1").Value;

        // Act
        Result<GameVersion> result = GameVersion.Create(version, DetectedAt, []);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.LotroNotationVersion.Value.ShouldBe("47.1.1");
        result.Value.DetectedAt.ShouldBe(DetectedAt);
        result.Value.Status.ShouldBe(GameVersionStatus.Unprocessed);
        result.Value.Id.Value.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public void Create_WithDefaultDetectedAt_ShouldThrowArgumentException()
    {
        // Arrange
        LotroNotationVersion version = LotroNotationVersion.Create("48.0").Value;

        // Assert
        Should.Throw<ArgumentException>(() => GameVersion.Create(version, default, []));
    }

    [Fact]
    public void Create_WithNullVersion_ShouldThrowArgumentNullException()
    {
        // Assert
        Should.Throw<ArgumentNullException>(() => GameVersion.Create(null!, DetectedAt, []));
    }

    [Fact]
    public void Create_WithNullRegisteredVersions_ShouldThrowArgumentNullException()
    {
        // Arrange
        LotroNotationVersion version = Number("48.0");

        // Assert
        Should.Throw<ArgumentNullException>(() => GameVersion.Create(version, DetectedAt, null!))
            .ParamName.ShouldBe("registeredVersions");
    }

    [Theory]
    [InlineData("49.2", "50")]
    [InlineData("48.7", "48.7.1")]
    [InlineData("48.9", "48.10")]
    [InlineData("49", "100")]
    public void Create_WhenHigherThanTheRegisteredVersion_ShouldSucceed(string registeredNumber, string newNumber)
    {
        // Arrange
        GameVersion registered = Registered(registeredNumber, day: 0);

        // Act
        Result<GameVersion> result = GameVersion.Create(Number(newNumber), DetectedAt.AddDays(1), [registered]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.LotroNotationVersion.ShouldBe(Number(newNumber));
    }

    [Theory]
    [InlineData("50", "49.2")]
    [InlineData("48.7.1", "48.7")]
    [InlineData("48.10", "48.9")]
    [InlineData("100", "49")]
    public void Create_WhenLowerThanTheRegisteredVersion_ShouldReturnFailure(string registeredNumber, string newNumber)
    {
        // Arrange
        GameVersion registered = Registered(registeredNumber, day: 0);

        // Act
        Result<GameVersion> result = GameVersion.Create(Number(newNumber), DetectedAt.AddDays(1), [registered]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.NotHigherThanEarlierVersions(
            Number(newNumber), Number(registeredNumber)));
    }

    [Theory]
    [InlineData(GameVersionStatus.Unprocessed)]
    [InlineData(GameVersionStatus.Processed)]
    [InlineData(GameVersionStatus.Superseded)]
    public void Create_WhenLowerThanAVersionOfAnyStatus_ShouldReturnFailure(GameVersionStatus status)
    {
        // Arrange
        GameVersion registered = Registered("50", day: 0, status);

        // Act
        Result<GameVersion> result = GameVersion.Create(Number("49.2"), DetectedAt.AddDays(1), [registered]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GameVersionEntity.NotHigherThanEarlierVersions");
    }

    [Fact]
    public void Create_WhenTheHighestNumberHasTheOldestDate_ShouldCompareWithThatNumber()
    {
        // Arrange
        GameVersion highest = Registered("50", day: 0);
        GameVersion newest = Registered("49.2", day: 5);

        // Act
        Result<GameVersion> result = GameVersion.Create(Number("49.3"), DetectedAt.AddDays(6), [highest, newest]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.NotHigherThanEarlierVersions(Number("49.3"), Number("50")));
    }

    [Fact]
    public void Create_WhenTheNumberIsRegisteredUnderAHigherOne_ShouldReportItAsTaken()
    {
        // Arrange: a repeated request must keep its own answer, not the one about the order.
        GameVersion same = Registered("48", day: 0);
        GameVersion higher = Registered("50", day: 1);

        // Act
        Result<GameVersion> result = GameVersion.Create(Number("48.0.0"), DetectedAt.AddDays(2), [same, higher]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.VersionAlreadyRegistered("48"));
    }

    [Theory]
    [InlineData(GameVersionStatus.Unprocessed)]
    [InlineData(GameVersionStatus.Processed)]
    [InlineData(GameVersionStatus.Superseded)]
    public void Renumber_OnAnyStatus_ShouldChangeOnlyTheNumber(GameVersionStatus status)
    {
        // Arrange
        GameVersion earlier = Registered("48.7", day: 0);
        GameVersion mistyped = Registered("50", day: 1, status);

        // Act
        Result result = mistyped.Renumber(Number("49.2"), [earlier, mistyped]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        mistyped.LotroNotationVersion.Value.ShouldBe("49.2");
        mistyped.Status.ShouldBe(status);
        mistyped.DetectedAt.ShouldBe(DetectedAt.AddDays(1));
    }

    [Fact]
    public void Renumber_BetweenItsNeighbours_ShouldSucceed()
    {
        // Arrange
        GameVersion earlier = Registered("48.9", day: 0);
        GameVersion mistyped = Registered("48.11", day: 1);
        GameVersion later = Registered("49", day: 2);

        // Act
        Result result = mistyped.Renumber(Number("48.10"), [later, mistyped, earlier]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        mistyped.LotroNotationVersion.Value.ShouldBe("48.10");
    }

    [Theory]
    [InlineData("48")]
    [InlineData("49")]
    public void Renumber_NotAboveEveryEarlierVersion_ShouldReturnFailureNamingTheHighestOne(string newNumber)
    {
        // Arrange
        GameVersion first = Registered("48.7", day: 0);
        GameVersion second = Registered("49.1", day: 1);
        GameVersion mistyped = Registered("50", day: 2);

        // Act
        Result result = mistyped.Renumber(Number(newNumber), [first, second, mistyped]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.NotHigherThanEarlierVersions(
            Number(newNumber), Number("49.1")));
        mistyped.LotroNotationVersion.Value.ShouldBe("50");
    }

    [Theory]
    [InlineData("49.5")]
    [InlineData("51")]
    public void Renumber_NotBelowEveryLaterVersion_ShouldReturnFailureNamingTheLowestOne(string newNumber)
    {
        // Arrange
        GameVersion mistyped = Registered("48", day: 0);
        GameVersion second = Registered("49.4", day: 1);
        GameVersion third = Registered("50.3", day: 2);

        // Act
        Result result = mistyped.Renumber(Number(newNumber), [mistyped, second, third]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.NotLowerThanLaterVersions(
            Number(newNumber), Number("49.4")));
        mistyped.LotroNotationVersion.Value.ShouldBe("48");
    }

    [Theory]
    [InlineData("48.7")]
    [InlineData("48.7.0")]
    [InlineData("50.3")]
    public void Renumber_ToANumberAnotherVersionHas_ShouldReturnFailure(string takenNumber)
    {
        // Arrange
        GameVersion earlier = Registered("48.7", day: 0);
        GameVersion mistyped = Registered("50", day: 1);
        GameVersion later = Registered("50.3", day: 2);

        // Act
        Result result = mistyped.Renumber(Number(takenNumber), [earlier, mistyped, later]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.VersionAlreadyRegistered(Number(takenNumber).Value));
        mistyped.LotroNotationVersion.Value.ShouldBe("50");
    }

    [Theory]
    [InlineData("49.2")]
    [InlineData("49.2.0")]
    public void Renumber_ToTheNumberItAlreadyHas_ShouldSucceedEvenOutOfOrder(string sameNumber)
    {
        // Arrange: 50 was registered earlier, so 49.2 breaks the order where it stands.
        GameVersion mistyped = Registered("50", day: 0);
        GameVersion version = Registered("49.2", day: 1);

        // Act
        Result result = version.Renumber(Number(sameNumber), [mistyped, version]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        version.LotroNotationVersion.Value.ShouldBe("49.2");
    }

    [Theory]
    [InlineData("48")]
    [InlineData("51")]
    public void Renumber_NextToAVersionWithTheSameDate_ShouldNotCompareWithIt(string newNumber)
    {
        // Arrange
        GameVersion sameMoment = Registered("49", day: 0);
        GameVersion mistyped = Registered("50", day: 0);

        // Act
        Result result = mistyped.Renumber(Number(newNumber), [sameMoment, mistyped]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        mistyped.LotroNotationVersion.Value.ShouldBe(newNumber);
    }

    [Fact]
    public void Renumber_WhenTheRegistryIsOutOfOrder_ShouldRepairTheWrongNumberFirst()
    {
        // Arrange: 50 is the mistake, so 49.2 cannot move until 50 is corrected.
        GameVersion first = Registered("48.7", day: 0);
        GameVersion mistyped = Registered("50", day: 1);
        GameVersion last = Registered("49.2", day: 2);
        GameVersion[] registry = [first, mistyped, last];

        // Act
        Result blocked = last.Renumber(Number("49.3"), registry);
        Result repair = mistyped.Renumber(Number("49.1"), registry);
        Result unblocked = last.Renumber(Number("49.3"), registry);

        // Assert
        blocked.IsFailure.ShouldBeTrue();
        blocked.Error.ShouldBe(DomainErrors.GameVersionEntity.NotHigherThanEarlierVersions(Number("49.3"), Number("50")));
        repair.IsSuccess.ShouldBeTrue();
        unblocked.IsSuccess.ShouldBeTrue();
        registry.Select(version => version.LotroNotationVersion.Value).ShouldBe(["48.7", "49.1", "49.3"]);
    }

    [Fact]
    public void Renumber_WithNullVersion_ShouldThrowArgumentNullException()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();

        // Assert
        Should.Throw<ArgumentNullException>(() => gameVersion.Renumber(null!, [gameVersion]));
    }

    [Fact]
    public void Renumber_WithNullRegisteredVersions_ShouldThrowArgumentNullException()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();

        // Assert
        Should.Throw<ArgumentNullException>(() => gameVersion.Renumber(Number("49"), null!))
            .ParamName.ShouldBe("registeredVersions");
    }

    [Fact]
    public void MarkProcessed_WhenUnprocessed_ShouldTransitionToProcessed()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();

        // Act
        Result result = gameVersion.MarkAsProcessed();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        gameVersion.Status.ShouldBe(GameVersionStatus.Processed);
    }

    [Fact]
    public void MarkProcessed_WhenAlreadyProcessed_ShouldSucceedIdempotently()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();
        gameVersion.MarkAsProcessed();

        // Act
        Result result = gameVersion.MarkAsProcessed();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        gameVersion.Status.ShouldBe(GameVersionStatus.Processed);
    }

    [Fact]
    public void MarkProcessed_WhenSuperseded_ShouldReturnFailure()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();
        gameVersion.MarkSuperseded();

        // Act
        Result result = gameVersion.MarkAsProcessed();

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.SupersededCannotBeProcessed(gameVersion.Id));
        gameVersion.Status.ShouldBe(GameVersionStatus.Superseded);
    }

    [Fact]
    public void MarkSuperseded_WhenUnprocessed_ShouldTransitionToSuperseded()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();

        // Act
        Result result = gameVersion.MarkSuperseded();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        gameVersion.Status.ShouldBe(GameVersionStatus.Superseded);
    }

    [Fact]
    public void MarkSuperseded_WhenAlreadySuperseded_ShouldSucceedIdempotently()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();
        gameVersion.MarkSuperseded();

        // Act
        Result result = gameVersion.MarkSuperseded();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        gameVersion.Status.ShouldBe(GameVersionStatus.Superseded);
    }

    [Fact]
    public void MarkSuperseded_WhenProcessed_ShouldReturnFailure()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();
        gameVersion.MarkAsProcessed();

        // Act
        Result result = gameVersion.MarkSuperseded();

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.ProcessedCannotBeSuperseded(gameVersion.Id));
        gameVersion.Status.ShouldBe(GameVersionStatus.Processed);
    }

    [Fact]
    public void EnsureCanBeDeleted_WhenUnprocessed_ShouldSucceed()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();

        // Act
        Result result = gameVersion.EnsureCanBeDeleted();

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void EnsureCanBeDeleted_WhenProcessed_ShouldReturnFailure()
    {
        // Arrange
        GameVersion gameVersion = CreateGameVersion();
        gameVersion.MarkAsProcessed();

        // Act
        Result result = gameVersion.EnsureCanBeDeleted();

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.GameVersionEntity.ProcessedCannotBeDeleted(gameVersion.Id));
    }

    [Fact]
    public void EnsureCanBeDeleted_WhenSuperseded_ShouldSucceed()
    {
        // Arrange: superseded means "registered, then skipped": MarkSuperseded refuses a processed
        // version, so no import ever landed against this one and nothing references it (#624).
        GameVersion gameVersion = CreateGameVersion();
        gameVersion.MarkSuperseded();

        // Act
        Result result = gameVersion.EnsureCanBeDeleted();

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    private static GameVersion CreateGameVersion(string version = "48.0") => Registered(version, day: 0);

    private static GameVersion Registered(
        string version,
        int day,
        GameVersionStatus status = GameVersionStatus.Unprocessed)
    {
        GameVersion gameVersion = GameVersion.Create(Number(version), DetectedAt.AddDays(day), []).Value;
        switch (status)
        {
            case GameVersionStatus.Processed:
                gameVersion.MarkAsProcessed();
                break;
            case GameVersionStatus.Superseded:
                gameVersion.MarkSuperseded();
                break;
        }

        return gameVersion;
    }

    private static LotroNotationVersion Number(string version) => LotroNotationVersion.Create(version).Value;
}

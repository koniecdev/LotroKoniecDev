using System.Collections.Generic;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.Progress;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Progress;

public sealed class GetPublicProgressHandlerTests
{
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Now = new(2026, 7, 10, 0, 0, 0, TimeSpan.Zero);
    private static readonly GameVersionId VersionId = GameVersionId.Create();

    private readonly List<TranslationReadModel> _readModels = [];
    private readonly List<GameVersionReadModel> _gameVersions = [];

    [Fact]
    public async Task Handle_WithMixedCatalog_ShouldBucketCountersAndPickTheNewestProcessedVersion()
    {
        // Arrange: 1 untranslated, 1 draft, 2 approved, 1 needs-review. The newest version is only
        // detected, so the older processed one is current.
        Given(1, TranslationStatus.Untranslated);
        Given(2, TranslationStatus.Draft);
        Given(3, TranslationStatus.Approved);
        Given(4, TranslationStatus.Approved);
        Given(5, TranslationStatus.NeedsReview);
        GivenVersion("48.1", Now.AddDays(-1), GameVersionStatus.Processed);
        GivenVersion("48.2", Now, GameVersionStatus.Unprocessed);

        // Act
        PublicProgressResponse progress = await HandleAsync();

        // Assert
        progress.Total.ShouldBe(5);
        progress.Translated.ShouldBe(4);
        progress.Approved.ShouldBe(2);
        progress.CurrentGameVersion.ShouldBe("48.1");
    }

    [Theory]
    [InlineData("50", "49.2")]
    [InlineData("48.10", "48.9")]
    [InlineData("100", "49")]
    public async Task Handle_WhenTheHigherNumberWasRegisteredFirst_ShouldStillReportIt(string higher, string lower)
    {
        // Arrange
        GivenVersion(higher, Now.AddDays(-1), GameVersionStatus.Processed);
        GivenVersion(lower, Now, GameVersionStatus.Processed);

        // Act
        PublicProgressResponse progress = await HandleAsync();

        // Assert
        progress.CurrentGameVersion.ShouldBe(higher);
    }

    [Fact]
    public async Task Handle_WithNoProcessedVersion_ShouldReportNoVersion()
    {
        // Arrange
        GivenVersion("48.1", Now.AddDays(-1), GameVersionStatus.Superseded);
        GivenVersion("48.2", Now, GameVersionStatus.Unprocessed);

        // Act
        PublicProgressResponse progress = await HandleAsync();

        // Assert
        progress.CurrentGameVersion.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_WhenTheVisitorHasLeft_ShouldStopInsteadOfWaitingForNumbers()
    {
        // Arrange: nothing is held yet, so a visitor has to wait for a count.
        GetPublicProgress.Handler handler =
            new(PublicProgressTestData.CreateSnapshot(() => new FakeReadDbContext(_readModels, _gameVersions)));

        // Act & Assert
        await Should.ThrowAsync<OperationCanceledException>(
            handler.Handle(new GetPublicProgress.Query(), new CancellationToken(canceled: true)).AsTask());
    }

    private async Task<PublicProgressResponse> HandleAsync()
    {
        GetPublicProgress.Handler handler =
            new(PublicProgressTestData.CreateSnapshot(() => new FakeReadDbContext(_readModels, _gameVersions)));

        Result<PublicProgressResponse> result =
            await handler.Handle(new GetPublicProgress.Query(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        return result.Value;
    }

    private void Given(int gossipId, TranslationStatus status, bool removed = false)
        => _readModels.Add(new TranslationReadModel(
            TranslationId.Create(),
            FileId,
            gossipId,
            $"source-{gossipId}",
            null,
            null,
            status == TranslationStatus.Untranslated ? null : "Polski tekst",
            null,
            null,
            null,
            status,
            VersionId,
            null,
            removed ? VersionId : null,
            Now,
            Now));

    private void GivenVersion(string notation, DateTimeOffset detectedAt, GameVersionStatus status)
        => _gameVersions.Add(new GameVersionReadModel(GameVersionId.Create(), notation, detectedAt, status));
}

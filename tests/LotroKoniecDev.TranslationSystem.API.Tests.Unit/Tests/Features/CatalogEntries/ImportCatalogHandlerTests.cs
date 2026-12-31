using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

/// <summary>
/// What stops an import before it opens the transaction, whose first steps lock a table and delete, and what the
/// caller gets when it fails. The write itself runs against a real database in <c>ImportCatalogTests</c>.
/// </summary>
public sealed class ImportCatalogHandlerTests
{
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly ICatalogEntryRepository _catalogEntryRepository = Substitute.For<ICatalogEntryRepository>();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly List<string> _callOrder = [];

    [Fact]
    public async Task Handle_WithNoStream_ShouldBeAValidationError()
    {
        // Act
        Result<CatalogImportSummary> result = await HandleAsync(new ImportCatalog.Command(null!, "Update 50.4"));

        // Assert
        result.Error.Code.ShouldBe("CatalogImport.Validation");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
        await _unitOfWork.DidNotReceive()
            .ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\u0000 \t")]
    public async Task Handle_WithNoUsableLabel_ShouldRefuseBeforeItReadsTheZip(string? label)
    {
        // Arrange: this is no zip, so a read would give another error.
        using MemoryStream noZip = new([1, 2, 3]);

        // Act
        Result<CatalogImportSummary> result = await HandleAsync(new ImportCatalog.Command(noZip, label));

        // Assert
        result.Error.Code.ShouldBe("CompanionDataset.Label.NullOrEmpty");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
        await _unitOfWork.DidNotReceive()
            .ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTheCallerGetsNoProfile_ShouldReturnThatErrorAndWriteNothing()
    {
        // Arrange
        Error noProfile = new("Translators.Unauthenticated", "No identity.", TypeOfError.Forbidden);
        using MemoryStream zip = new(CompanionZip.OfEveryFixture());

        // Act
        Result<CatalogImportSummary> result = await HandleAsync(
            new ImportCatalog.Command(zip, "Update 50.4"), Result.Failure<TranslatorId>(noProfile));

        // Assert
        result.Error.ShouldBe(noProfile);
        await _unitOfWork.DidNotReceive()
            .ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WithAZipThatIsRefused_ShouldReturnThatErrorAndWriteNothing()
    {
        // Arrange
        using MemoryStream zip = new(CompanionZip.OfWithLists((CompanionZip.Quests, "<quests/>")));

        // Act
        Result<CatalogImportSummary> result = await HandleAsync(new ImportCatalog.Command(zip, "Update 50.4"));

        // Assert
        result.Error.Code.ShouldBe("CatalogImport.NoEntries");
        await _unitOfWork.DidNotReceive()
            .ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_WhenTheStatisticsFailAfterAFailedImport_ShouldThrowTheErrorOfTheImportAndWarn()
    {
        // Arrange
        InvalidOperationException importFailure = new("The import failed.");
        InvalidOperationException statisticsFailure = new("The statistics failed.");
        _unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(importFailure);
        _catalogEntryRepository.RefreshQueryPlannerStatisticsAsync(Arg.Any<CancellationToken>())
            .ThrowsAsync(statisticsFailure);
        using MemoryStream zip = new(CompanionZip.OfEveryFixture());

        // Act
        InvalidOperationException thrown = await Should.ThrowAsync<InvalidOperationException>(
            () => HandleAsync(new ImportCatalog.Command(zip, "Update 50.4")));

        // Assert
        thrown.ShouldBeSameAs(importFailure);
        CapturingLoggerFactory.LogEntry warning = _loggerFactory.Entries.ShouldHaveSingleItem();
        (warning.EventId.Id, warning.Level, warning.Exception).ShouldBe((1202, LogLevel.Warning, statisticsFailure));
    }

    [Fact]
    public async Task Handle_AGoodImport_ShouldAskForANewCountOfTheProgressAfterTheCommit()
    {
        // Arrange
        _unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await call.Arg<Func<CancellationToken, Task>>()(CancellationToken.None);
                _callOrder.Add("commit");
            });
        using MemoryStream zip = new(CompanionZip.OfEveryFixture());

        // Act
        Result<CatalogImportSummary> result = await HandleAsync(new ImportCatalog.Command(zip, "Update 50.4"));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _callOrder.ShouldBe(["commit", nameof(ICatalogProgressRefreshScheduler.ScheduleCatalogCount)]);
    }

    [Fact]
    public async Task Handle_AFailedImport_ShouldAskForANewCountToo()
    {
        // Arrange: the commit can have landed and only its answer was lost, so the catalog may be the new one.
        _unitOfWork.ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("The import failed."));
        using MemoryStream zip = new(CompanionZip.OfEveryFixture());

        // Act
        await Should.ThrowAsync<InvalidOperationException>(
            () => HandleAsync(new ImportCatalog.Command(zip, "Update 50.4")));

        // Assert
        _callOrder.ShouldBe([nameof(ICatalogProgressRefreshScheduler.ScheduleCatalogCount)]);
    }

    [Fact]
    public async Task Handle_AnImportRefusedBeforeItsWrite_ShouldAskForNoCount()
    {
        // Arrange
        using MemoryStream zip = new(CompanionZip.OfWithLists((CompanionZip.Quests, "<quests/>")));

        // Act
        Result<CatalogImportSummary> result = await HandleAsync(new ImportCatalog.Command(zip, "Update 50.4"));

        // Assert
        result.IsFailure.ShouldBeTrue();
        _callOrder.ShouldBeEmpty();
    }

    private async Task<Result<CatalogImportSummary>> HandleAsync(
        ImportCatalog.Command command, Result<TranslatorId>? provisioned = null)
    {
        ImportCatalog.Handler handler = new(
            new ImportCatalog.Validator(),
            new StubTranslatorProvisioner(provisioned ?? Result.Success(TranslatorId.Create())),
            _catalogEntryRepository,
            Substitute.For<ICompanionDatasetRepository>(),
            new FakeReadDbContext([]),
            _unitOfWork,
            new RecordingCatalogProgressScheduler(_callOrder),
            TimeProvider.System,
            Microsoft.Extensions.Options.Options.Create(new CatalogImportSettings()),
            _loggerFactory.CreateLogger<ImportCatalog.Handler>());

        return await handler.Handle(command, CancellationToken.None);
    }
}

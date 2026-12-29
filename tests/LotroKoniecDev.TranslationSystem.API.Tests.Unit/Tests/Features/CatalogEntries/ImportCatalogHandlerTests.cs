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
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

/// <summary>
/// What stops an import before it opens the transaction, whose first steps lock a table and delete. The write
/// itself runs against a real database in <c>ImportCatalogTests</c>.
/// </summary>
public sealed class ImportCatalogHandlerTests
{
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();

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
        using MemoryStream zip = new(CompanionZip.Of((CompanionZip.Quests, "<quests/>")));

        // Act
        Result<CatalogImportSummary> result = await HandleAsync(new ImportCatalog.Command(zip, "Update 50.4"));

        // Assert
        result.Error.Code.ShouldBe("CatalogImport.NoEntries");
        await _unitOfWork.DidNotReceive()
            .ExecuteInTransactionAsync(Arg.Any<Func<CancellationToken, Task>>(), Arg.Any<CancellationToken>());
    }

    private async Task<Result<CatalogImportSummary>> HandleAsync(
        ImportCatalog.Command command, Result<TranslatorId>? provisioned = null)
    {
        ImportCatalog.Handler handler = new(
            new ImportCatalog.Validator(),
            new StubTranslatorProvisioner(provisioned ?? Result.Success(TranslatorId.Create())),
            Substitute.For<ICatalogEntryRepository>(),
            Substitute.For<ICompanionDatasetRepository>(),
            _unitOfWork,
            TimeProvider.System,
            Microsoft.Extensions.Options.Options.Create(new CatalogImportSettings()),
            NullLogger<ImportCatalog.Handler>.Instance);

        return await handler.Handle(command, CancellationToken.None);
    }
}

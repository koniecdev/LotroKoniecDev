using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Primitives.Projections;
using LotroKoniecDev.TranslationSystem.ReadModels.Projections;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.TranslationFiles;

public sealed class GetTranslationFileHashHandlerTests
{
    private const string Language = "pl";
    private const string OlderHash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string NewerHash = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    private readonly CurrentTranslationFileHash _currentHash = new();

    [Theory]
    [InlineData("de")]
    [InlineData("")]
    [InlineData("pl-PL")]
    public async Task Handle_WhenLanguageUnsupported_ShouldReturnValidationErrorAlsoWithAHeldHash(string language)
    {
        // Arrange
        _currentHash.Set(Language, NewerHash);

        // Act
        Result<string> result = await HandleAsync(language, storedFiles: []);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFiles.UnsupportedLanguage");
    }

    [Fact]
    public async Task Handle_WhenNoFileWasBuilt_ShouldReturnNotFoundAndHoldNothing()
    {
        // Act
        Result<string> result = await HandleAsync(Language, storedFiles: []);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("TranslationFiles.NotFound");
        _currentHash.Find(Language).ShouldBeNull();
    }

    [Theory]
    [InlineData("pl")]
    [InlineData("PL")]
    public async Task Handle_WhenNothingIsHeld_ShouldReturnTheStoredHashAndHoldIt(string language)
    {
        // Act
        Result<string> result = await HandleAsync(language, [StoredFile(OlderHash)]);

        // Assert: held under the one supported code, whatever the address says.
        result.Value.ShouldBe(OlderHash);
        _currentHash.Find(Language).ShouldBe(OlderHash);
    }

    [Theory]
    [InlineData("pl")]
    [InlineData("PL")]
    public async Task Handle_WithAHeldHash_ShouldReturnItWithoutAskingTheDatabase(string language)
    {
        // Arrange
        _currentHash.Set(Language, NewerHash);
        IEnumerable<PrecomputedTranslationFileReadModel> unreadable = Enumerable.Range(1, 1)
            .Select<int, PrecomputedTranslationFileReadModel>(_ => throw new InvalidOperationException("The database was asked."));

        // Act
        Result<string> result = await HandleAsync(language, unreadable);

        // Assert
        result.Value.ShouldBe(NewerHash);
    }

    [Fact]
    public async Task Handle_WhenARebuildFinishesDuringTheRead_ShouldReturnTheNewerHash()
    {
        // Act
        Result<string> result = await HandleAsync(Language, StoredFileReadWhileARebuildFinishes());

        // Assert
        result.Value.ShouldBe(NewerHash);
        _currentHash.Find(Language).ShouldBe(NewerHash);
    }

    private async Task<Result<string>> HandleAsync(
        string language,
        IEnumerable<PrecomputedTranslationFileReadModel> storedFiles)
    {
        GetTranslationFile.HashHandler handler = new(_currentHash, new FakeReadDbContext([], storedFiles: storedFiles));
        return await handler.Handle(new GetTranslationFile.HashQuery(language), CancellationToken.None);
    }

    private IEnumerable<PrecomputedTranslationFileReadModel> StoredFileReadWhileARebuildFinishes()
    {
        yield return StoredFile(OlderHash);
        _currentHash.Set(Language, NewerHash);
    }

    private static PrecomputedTranslationFileReadModel StoredFile(string contentHash)
        => new(PrecomputedTranslationFileId.Create(), Language, "1||1||Alfa||NULL||NULL||1", contentHash, DateTimeOffset.UnixEpoch);
}

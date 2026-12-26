using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.Patching;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Tests.Unit.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>
/// The font step inside a whole launch (ADR-0083): the real launch strategy, run flow and font step over one DAT kept
/// in memory. The translation file is unchanged unless a test says otherwise, as it is for a player who already has
/// the Polish texts.
/// </summary>
public sealed class SimplifiedGameLaunchingStrategyFontTests : IDisposable
{
    private const string DatFilePath = "/game/client_local_English.dat";
    private const string VersionFilePath = "/data/last_known_game_version.txt";
    private const string TranslationFilePath = "/translations/polish.txt";
    private const string TranslationHash = "abc123def456";
    private const string EarlierTranslationHash = "000111222333";
    private const int SharedStyles = 0x22000002;
    private const int DeedLog = 0x22000045;
    private const int DefaultFont = 0x58000000;
    private const int Verdana14 = 0x42000001;
    private const int Verdana16 = 0x42000018;
    private const int Version = 7;
    private const int Iteration = 26739;

    /// <summary>The number of the font without Polish letters, after the id of the font property.</summary>
    private static readonly byte[] LayoutWithVerdanaBold16 = [0xE9, 0x06, 0x00, 0x00, 0xFD, 0x00, 0x00, 0x42];
    private static readonly byte[] LayoutWithVerdana16 = [0xE9, 0x06, 0x00, 0x00, 0x18, 0x00, 0x00, 0x42];
    private static readonly byte[] DefaultFontLucidaConsole12 = [0x28, 0x00, 0x00, 0x42];
    private static readonly byte[] DefaultFontVerdana14 = [0x01, 0x00, 0x00, 0x42];

    private readonly InMemoryDatFileHandler _dat = new();
    private readonly IGameVersionFileStore _versionStore = Substitute.For<IGameVersionFileStore>();
    private readonly IPatchingService _patchingService = Substitute.For<IPatchingService>();
    private readonly IGameLauncher _launcher = Substitute.For<IGameLauncher>();
    private readonly SimplifiedGameLaunchingStrategy _sut;

    public void Dispose() => _dat.Dispose();

    [Fact]
    public async Task ExecuteAsync_TextsUpToDate_ShouldStillReplaceTheFonts()
    {
        // Act
        Result<GameLaunchingResponse> result = await Launch();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.TranslationsApplied.ShouldBeFalse();
        result.Value.IsGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(LayoutWithVerdana16);
        _dat.RecordOf(DefaultFont).Data.ShouldBe(DefaultFontVerdana14);
    }

    [Fact]
    public async Task ExecuteAsync_ASecondLaunch_ShouldNotOpenTheGameFileForWriting()
    {
        // Arrange
        await Launch();
        int writeOpensAfterFirstLaunch = _dat.WriteOpenCount;

        // Act
        await Launch();

        // Assert
        _dat.WriteOpenCount.ShouldBe(writeOpensAfterFirstLaunch);
    }

    [Theory]
    [InlineData(SharedStyles)]
    [InlineData(DeedLog)]
    [InlineData(DefaultFont)]
    public async Task ExecuteAsync_ARequiredRecordIsMissing_ShouldReportItAndStillStartTheLauncher(int missingFileId)
    {
        // Arrange
        _dat.RemoveSubFile(missingFileId);

        // Act
        Result<GameLaunchingResponse> result = await Launch();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsGameFileDamaged.ShouldBeTrue();
        _dat.WriteCount.ShouldBe(0);
        _launcher.Received(1).Launch(DatFilePath);
    }

    [Fact]
    public async Task ExecuteAsync_NoRightToWriteAndTextsUpToDate_ShouldStillStartTheLauncher()
    {
        // Arrange
        _dat.RefuseWriteAccess = true;

        // Act
        Result<GameLaunchingResponse> result = await Launch();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(LayoutWithVerdanaBold16);
        _launcher.Received(1).Launch(DatFilePath);
    }

    [Fact]
    public async Task ExecuteAsync_NewTextsThatCannotBeWritten_ShouldStopBeforeTheFontsAndTheLauncher()
    {
        // Arrange
        _versionStore.ReadStoredVersion(VersionFilePath)
            .Returns(Result.Success<StoredVersionInfo?>(new StoredVersionInfo(null, 100, 200, EarlierTranslationHash)));
        _patchingService.ApplyTranslations(TranslationFilePath, DatFilePath)
            .Returns(Result.Failure<PatchSummaryResponse>(DomainErrors.DatFile.CannotOpen(DatFilePath)));

        // Act
        Result<GameLaunchingResponse> result = await Launch();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameLaunch.RepatchFailedCode);
        _dat.RecordOf(SharedStyles).Data.ShouldBe(LayoutWithVerdanaBold16);
        _launcher.DidNotReceive().Launch(Arg.Any<string>());
    }

    [Fact]
    public async Task ExecuteAsync_TheFontStepThrows_ShouldStillStartTheLauncher()
    {
        // Arrange
        _dat.FlushException = new InvalidOperationException("native fault");

        // Act
        Result<GameLaunchingResponse> result = await Launch();

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _launcher.Received(1).Launch(DatFilePath);
    }

    public SimplifiedGameLaunchingStrategyFontTests()
    {
        IFileHasher fileHasher = Substitute.For<IFileHasher>();
        fileHasher.ComputeHash(TranslationFilePath).Returns(Result.Success(TranslationHash));

        _versionStore.ReadStoredVersion(VersionFilePath)
            .Returns(Result.Success<StoredVersionInfo?>(new StoredVersionInfo(null, 100, 200, TranslationHash)));
        _versionStore
            .SaveVersion(VersionFilePath, Arg.Any<string?>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>())
            .Returns(Result.Success());

        ISubFileWipeDetector wipeDetector = Substitute.For<ISubFileWipeDetector>();
        wipeDetector.Detect(DatFilePath, TranslationFilePath).Returns(WipedSubFileSet.None);

        _launcher.Launch(DatFilePath).Returns(Result.Success());

        _sut = new SimplifiedGameLaunchingStrategy(
            new PatchIfNeededService(
                Substitute.For<IGameProcessDetector>(),
                fileHasher,
                _versionStore,
                Substitute.For<IDatVersionReader>(),
                _patchingService,
                wipeDetector,
                new GameFontService(_dat, NullLogger<GameFontService>.Instance),
                NullLogger<PatchIfNeededService>.Instance),
            _launcher,
            NullLogger<SimplifiedGameLaunchingStrategy>.Instance);

        _dat.AddRecord(SharedStyles, LayoutWithVerdanaBold16, Version, Iteration);
        _dat.AddRecord(DeedLog, LayoutWithVerdana16, Version, Iteration);
        _dat.AddRecord(DefaultFont, DefaultFontLucidaConsole12, Version, Iteration);
        _dat.AddNonTextSubFile(Verdana14, Iteration);
        _dat.AddNonTextSubFile(Verdana16, Iteration);
    }

    private ValueTask<Result<GameLaunchingResponse>> Launch() =>
        _sut.ExecuteAsync(
            new GameLaunchingCommand(DatFilePath, VersionFilePath, TranslationFilePath),
            CancellationToken.None);
}

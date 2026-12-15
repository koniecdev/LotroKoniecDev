using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>When the uninstaller asks „Przywrócić angielską wersję gry?” (spec 0022).</summary>
public sealed class FindEnglishRestoreQueryHandlerTests
{
    private const string DatFilePath = "/game/client_local_English.dat";

    private static readonly DesktopPatchFiles Files = new("/app/data/games/key/polish.txt", "/app/data/games/key/last_known_game_version.txt");

    private readonly ICleanStartFiles _files = Substitute.For<ICleanStartFiles>();
    private readonly FindEnglishRestoreQueryHandler _sut;

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, false, false, false)]
    public async Task Handle_AGameFolderWithTheLauncher_AsksOnlyWhenAFileOfOursIsThere(
        bool hasGameFile, bool hasSetAside, bool isClean, bool expected)
    {
        // Arrange
        _files.Inspect(DatFilePath).Returns(State(hasGameFile, hasSetAside, hasLauncher: true));
        _files.ReadMarks(Files).Returns(new CleanStartMarks(IsRequested: false, IsClean: isClean));

        // Act
        Result<bool> result = await Find();

        // Assert
        result.Value.ShouldBe(expected);
    }

    [Fact]
    public async Task Handle_AFolderWithoutTheLauncher_AsksNothing()
    {
        // Arrange: any program of the player can change config.json, so the folder must be a game's.
        _files.Inspect(DatFilePath).Returns(State(hasGameFile: true, hasSetAside: true, hasLauncher: false));

        // Act
        Result<bool> result = await Find();

        // Assert
        result.Value.ShouldBeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Handle_NoPath_IsAValidationFailure(string path)
    {
        // Act
        Result<bool> result = await _sut.Handle(new FindEnglishRestoreQuery(path, Files), CancellationToken.None);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
    }

    public FindEnglishRestoreQueryHandlerTests()
    {
        _sut = new FindEnglishRestoreQueryHandler(_files);
    }

    private static CleanStartFileState State(bool hasGameFile, bool hasSetAside, bool hasLauncher) =>
        new(hasGameFile, hasSetAside, hasLauncher, GameFileLength: 100, GameFileRecordedLength: 100, SetAsideLength: 100, IsGameFileInUse: false);

    private ValueTask<Result<bool>> Find() =>
        _sut.Handle(new FindEnglishRestoreQuery(DatFilePath, Files), CancellationToken.None);
}

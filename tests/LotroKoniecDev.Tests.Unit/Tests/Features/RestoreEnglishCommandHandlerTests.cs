using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>The uninstaller's answer (spec 0022, owner decision of 2026-12-14).</summary>
public sealed class RestoreEnglishCommandHandlerTests
{
    private const string DatFilePath = "/game/client_local_English.dat";

    private static readonly DesktopPatchFiles Files = new("/app/data/games/key/polish.txt", "/app/data/games/key/last_known_game_version.txt");

    private readonly ICleanStartFiles _files = Substitute.For<ICleanStartFiles>();
    private readonly IGameProcessDetector _processDetector = Substitute.For<IGameProcessDetector>();
    private readonly RestoreEnglishCommandHandler _sut;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Handle_Tak_DeletesEveryGameFileOfOursAndClearsThePatchState(bool hasGameFile, bool hasSetAside)
    {
        // Arrange
        GivenGameFolder(hasGameFile, hasSetAside);

        // Act
        Result<EnglishRestoreOutcome> result = await Restore(restoreEnglish: true);

        // Assert
        result.Value.ShouldBe(EnglishRestoreOutcome.Restored);
        _files.Received(1).DeleteGameFile(DatFilePath);
        _files.Received(1).DeleteSetAside(DatFilePath);
        _files.Received(1).ResetPatchState(Files);
    }

    [Fact]
    public async Task Handle_NieWithOnlyTheGameFile_ChangesNothing()
    {
        // Arrange
        GivenGameFolder(hasGameFile: true, hasSetAside: false);

        // Act
        Result<EnglishRestoreOutcome> result = await Restore(restoreEnglish: false);

        // Assert
        result.Value.ShouldBe(EnglishRestoreOutcome.NothingChanged);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task Handle_NieWithOnlyTheFileSetAside_PutsItBack()
    {
        // Arrange
        GivenGameFolder(hasGameFile: false, hasSetAside: true);

        // Act
        Result<EnglishRestoreOutcome> result = await Restore(restoreEnglish: false);

        // Assert: the old file goes back with the ledger that describes it.
        result.Value.ShouldBe(EnglishRestoreOutcome.PutBack);
        _files.Received(1).PutBack(DatFilePath);
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task Handle_NieWithTheLaunchersNewFileAndTheOldOne_KeepsTheNewOne()
    {
        // Arrange
        GivenGameFolder(hasGameFile: true, hasSetAside: true);

        // Act
        Result<EnglishRestoreOutcome> result = await Restore(restoreEnglish: false);

        // Assert
        result.Value.ShouldBe(EnglishRestoreOutcome.OldFileDeleted);
        _files.Received(1).DeleteSetAside(DatFilePath);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
        _files.Received(1).ResetPatchState(Files);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_TheGameRuns_ChangesNoFile(bool restoreEnglish)
    {
        // Arrange: the game can hold its file with delete sharing, so a delete that works proves nothing.
        GivenGameFolder(hasGameFile: true, hasSetAside: true);
        _processDetector.IsLotroRunning().Returns(true);

        // Act
        Result<EnglishRestoreOutcome> result = await Restore(restoreEnglish);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameLaunch.AlreadyRunningCode);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
        _files.DidNotReceive().DeleteSetAside(Arg.Any<string>());
        _files.DidNotReceive().PutBack(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_TheGameFileCannotBeDeleted_IsAFailureAndKeepsTheRest()
    {
        // Arrange
        GivenGameFolder(hasGameFile: true, hasSetAside: true);
        _files.DeleteGameFile(DatFilePath).Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(DatFilePath, "denied")));

        // Act
        Result<EnglishRestoreOutcome> result = await Restore(restoreEnglish: true);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.AccessDeniedCode);
        _files.DidNotReceive().DeleteSetAside(Arg.Any<string>());
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task Handle_NoPath_IsAValidationFailureAndTouchesNothing()
    {
        // Act
        Result<EnglishRestoreOutcome> result = await _sut.Handle(new RestoreEnglishCommand("", Files, RestoreEnglish: true), CancellationToken.None);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
    }

    public RestoreEnglishCommandHandlerTests()
    {
        _files.PutBack(Arg.Any<string>()).Returns(Result.Success());
        _files.DeleteGameFile(Arg.Any<string>()).Returns(Result.Success());
        _files.DeleteSetAside(Arg.Any<string>()).Returns(Result.Success());
        _files.ResetPatchState(Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
        _sut = new RestoreEnglishCommandHandler(
            _files, _processDetector, new RestoreEnglishCommandValidator(), NullLogger<RestoreEnglishCommandHandler>.Instance);
    }

    private void GivenGameFolder(bool hasGameFile, bool hasSetAside) =>
        _files.Inspect(DatFilePath).Returns(new CleanStartFileState(
            hasGameFile, hasSetAside, HasLauncher: true, GameFileLength: 100, SetAsideLength: 100, HasJournal: false, IsGameFileInUse: false));

    private ValueTask<Result<EnglishRestoreOutcome>> Restore(bool restoreEnglish) =>
        _sut.Handle(new RestoreEnglishCommand(DatFilePath, Files, restoreEnglish), CancellationToken.None);
}

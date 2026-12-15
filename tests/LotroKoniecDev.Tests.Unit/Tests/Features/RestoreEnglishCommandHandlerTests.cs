using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>The uninstaller's „Tak” (spec 0022, owner decision of 2026-12-14).</summary>
public sealed class RestoreEnglishCommandHandlerTests
{
    private const string DatFilePath = "/game/client_local_English.dat";

    private static readonly DesktopPatchFiles Files = new("/app/data/games/key/polish.txt", "/app/data/games/key/last_known_game_version.txt");

    private readonly ICleanStartFiles _files = Substitute.For<ICleanStartFiles>();
    private readonly IGameProcessDetector _processDetector = Substitute.For<IGameProcessDetector>();
    private readonly RestoreEnglishCommandHandler _sut;

    [Fact]
    public async Task Handle_Tak_DeletesEveryGameFileOfOursAndClearsThePatchState()
    {
        // Act
        Result result = await Restore();

        // Assert: a later install then patches from zero instead of trusting the old stored hash.
        result.IsSuccess.ShouldBeTrue();
        _files.Received(1).ForgetStoredHash(Files);
        _files.Received(1).DeleteGameFile(DatFilePath);
        _files.Received(1).DeleteSetAside(DatFilePath);
        _files.Received(1).ResetPatchState(Files);
    }

    [Fact]
    public async Task Handle_TheGameRuns_ChangesNoFile()
    {
        // Arrange: the game can hold its file with delete sharing, so a delete that works proves nothing.
        _processDetector.IsLotroRunning().Returns(true);

        // Act
        Result result = await Restore();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameLaunch.AlreadyRunningCode);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
        _files.DidNotReceive().DeleteSetAside(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_TheStoredHashCannotGo_IsAFailureAndDeletesNoGameFile()
    {
        // Arrange: with the game file gone no „Graj” comes to fix a hash that stays, and a later install would skip its patch.
        _files.ForgetStoredHash(Files).Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(Files.GameVersionFilePath, "locked")));

        // Act
        Result result = await Restore();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
        _files.DidNotReceive().DeleteSetAside(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_TheGameFileCannotBeDeleted_IsAFailureAndKeepsTheRest()
    {
        // Arrange
        _files.DeleteGameFile(DatFilePath).Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(DatFilePath, "denied")));

        // Act
        Result result = await Restore();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.AccessDeniedCode);
        _files.DidNotReceive().DeleteSetAside(Arg.Any<string>());
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task Handle_TheFileSetAsideCannotBeDeleted_IsAFailureAndKeepsThePatchState()
    {
        // Arrange
        _files.DeleteSetAside(DatFilePath).Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(DatFilePath, "locked")));

        // Act
        Result result = await Restore();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        _files.DidNotReceive().ResetPatchState(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task Handle_ThePatchStateCannotBeCleared_IsAFailure()
    {
        // Arrange
        _files.ResetPatchState(Files).Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(Files.GameVersionFilePath, "locked")));

        // Act
        Result result = await Restore();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Handle_NoPath_IsAValidationFailureAndTouchesNothing(string path)
    {
        // Act
        Result result = await _sut.Handle(new RestoreEnglishCommand(path, Files), CancellationToken.None);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
        _files.DidNotReceive().DeleteGameFile(Arg.Any<string>());
    }

    public RestoreEnglishCommandHandlerTests()
    {
        _files.ForgetStoredHash(Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
        _files.DeleteGameFile(Arg.Any<string>()).Returns(Result.Success());
        _files.DeleteSetAside(Arg.Any<string>()).Returns(Result.Success());
        _files.ResetPatchState(Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
        _sut = new RestoreEnglishCommandHandler(
            _files, _processDetector, new RestoreEnglishCommandValidator(), NullLogger<RestoreEnglishCommandHandler>.Instance);
    }

    private ValueTask<Result> Restore() =>
        _sut.Handle(new RestoreEnglishCommand(DatFilePath, Files), CancellationToken.None);
}

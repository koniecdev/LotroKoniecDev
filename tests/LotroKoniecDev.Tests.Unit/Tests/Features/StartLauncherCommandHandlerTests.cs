using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class StartLauncherCommandHandlerTests
{
    private const string GameFolder = "/game";

    private readonly IGameLauncher _gameLauncher = Substitute.For<IGameLauncher>();
    private readonly StartLauncherCommandHandler _sut;

    [Fact]
    public async Task Handle_AGameFolder_StartsTheLauncherFromTheFolder()
    {
        // Arrange: a clean start may have just renamed the game file, so the folder is all there is.
        _gameLauncher.Launch(Arg.Any<string>()).Returns(Result.Failure(Error.Failure("Test.WrongPath", "not the folder")));
        _gameLauncher.Launch(GameFolder).Returns(Result.Success());

        // Act
        Result result = await _sut.Handle(new StartLauncherCommand(GameFolder), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Handle_TheLauncherIsMissing_IsThatFailure()
    {
        // Arrange
        _gameLauncher.Launch(GameFolder).Returns(Result.Failure(DomainErrors.GameLaunch.LauncherNotFound(GameFolder)));

        // Act
        Result result = await _sut.Handle(new StartLauncherCommand(GameFolder), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameLaunch.LauncherNotFoundCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Handle_NoFolder_IsAValidationFailureAndStartsNothing(string folder)
    {
        // Act
        Result result = await _sut.Handle(new StartLauncherCommand(folder), CancellationToken.None);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
        _gameLauncher.DidNotReceive().Launch(Arg.Any<string>());
    }

    public StartLauncherCommandHandlerTests()
    {
        _sut = new StartLauncherCommandHandler(
            _gameLauncher, new StartLauncherCommandValidator(), NullLogger<StartLauncherCommandHandler>.Instance);
    }
}

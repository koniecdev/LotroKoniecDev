using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class GrantGameFolderAccessCommandHandlerTests : IDisposable
{
    private const string SavedPath = @"D:\link\client_local_English.dat";

    private const string Folder = @"C:\Program Files (x86)\LOTRO";

    private static readonly GameFolderFacts Facts =
        new(Folder + @"\client_local_English.dat", @"C:\Windows", HasLauncher: true);

    private readonly IWriteAccessChecker _writeAccessChecker = Substitute.For<IWriteAccessChecker>();
    private readonly IGameFolderGrantor _grantor = Substitute.For<IGameFolderGrantor>();
    private readonly IHeldGameFile _heldGameFile = Substitute.For<IHeldGameFile>();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly GrantGameFolderAccessCommandHandler _sut;

    public void Dispose()
    {
        _heldGameFile.Dispose();
        _loggerFactory.Dispose();
    }

    [Fact]
    public async Task Handle_NullCommand_Throws()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => _sut.Handle(null!, CancellationToken.None).AsTask());
    }

    [Theory]
    [InlineData(GameFolderGrantScope.WholeFolder)]
    [InlineData(GameFolderGrantScope.GameFileOnly)]
    public async Task Handle_TheFolderThePlayerSaw_GivesExactlyTheChosenRightsWhileTheFileIsHeld(GameFolderGrantScope scope)
    {
        // Arrange
        _heldGameFile.GrantAsync(scope, Arg.Any<CancellationToken>()).Returns(Result.Success(0));

        // Act
        Result<GameFolderGrantOutcome> result = await Grant(scope);

        // Assert: the grant and the release leave no other trace in the result.
        result.Value.ShouldBe(GameFolderGrantOutcome.Granted);
        Received.InOrder(() =>
        {
            _heldGameFile.GrantAsync(scope, Arg.Any<CancellationToken>());
            _heldGameFile.Dispose();
        });
    }

    [Fact]
    public async Task Handle_TheToolEndedWithAnErrorButTheFileCanBeWritten_IsGranted()
    {
        // Arrange: icacls can fail on one locked file of the folder and still open the game file.
        _heldGameFile.GrantAsync(Arg.Any<GameFolderGrantScope>(), Arg.Any<CancellationToken>()).Returns(Result.Success(5));

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Value.ShouldBe(GameFolderGrantOutcome.Granted);
    }

    [Theory]
    [InlineData(DatFileWriteRefusal.InUse)]
    [InlineData(DatFileWriteRefusal.ReadOnly)]
    public async Task Handle_AnotherReasonStillStopsTheWrite_IsGrantedAndThePatchSaysTheReason(DatFileWriteRefusal refusal)
    {
        // Arrange
        _writeAccessChecker.CheckFile(SavedPath).Returns(new DatFileWriteCheck(refusal));

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Value.ShouldBe(GameFolderGrantOutcome.Granted);
    }

    [Fact]
    public async Task Handle_WindowsStillRefusesTheWrite_IsAFailure()
    {
        // Arrange: the tool says it worked, and an antivirus still blocks the file.
        _writeAccessChecker.CheckFile(SavedPath).Returns(new DatFileWriteCheck(DatFileWriteRefusal.AccessDenied));

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.StillDeniedCode);
    }

    [Fact]
    public async Task Handle_ThePlayerSaysNoAtTheWindowsPrompt_IsTheirChoiceAndNoWarning()
    {
        // Arrange
        _heldGameFile.GrantAsync(Arg.Any<GameFolderGrantScope>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<int>(DomainErrors.GameFolderAccess.PromptDeclined));

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Value.ShouldBe(GameFolderGrantOutcome.PromptDeclined);
        _loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public async Task Handle_TheToolDoesNotStart_IsThatFailure()
    {
        // Arrange
        _heldGameFile.GrantAsync(Arg.Any<GameFolderGrantScope>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<int>(DomainErrors.GameFolderAccess.ToolNotStarted("blocked")));

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.ToolNotStartedCode);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\client_local_English.dat", DomainErrors.GameFolderAccess.FolderChangedCode)]
    [InlineData(@"C:\Program Files (x86)\Other\client_local_English.dat", DomainErrors.GameFolderAccess.FolderChangedCode)]
    public async Task Handle_TheSavedPathNowLeadsToAnotherFolder_GivesNoRights(string realPath, string expectedCode)
    {
        // Arrange: a program moved the link after the player read the question.
        _heldGameFile.Facts.Returns(Facts with { GameFilePath = realPath });

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Error.Code.ShouldBe(expectedCode);
        await _heldGameFile.DidNotReceive().GrantAsync(Arg.Any<GameFolderGrantScope>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_TheGuardRefusesTheFolderByNow_GivesNoRights()
    {
        // Arrange
        _heldGameFile.Facts.Returns(Facts with { HasLauncher = false });

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.FolderRefusedCode);
        await _heldGameFile.DidNotReceive().GrantAsync(Arg.Any<GameFolderGrantScope>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Handle_TheGameFileCannotBeHeld_GivesNoRights()
    {
        // Arrange
        Error unreadable = DomainErrors.GameFolderAccess.GameFileUnreadable(SavedPath, "locked");
        _grantor.Hold(SavedPath).Returns(Result.Failure<IHeldGameFile>(unreadable));

        // Act
        Result<GameFolderGrantOutcome> result = await Grant();

        // Assert
        result.Error.ShouldBe(unreadable);
    }

    public static TheoryData<GrantGameFolderAccessCommand> CommandsThatAreRefused() =>
    [
        new("", Folder, GameFolderGrantScope.WholeFolder),
        new(SavedPath, " ", GameFolderGrantScope.WholeFolder),
        new(SavedPath, Folder, default),
        new(SavedPath, Folder, (GameFolderGrantScope)3)
    ];

    [Theory]
    [MemberData(nameof(CommandsThatAreRefused))]
    public async Task Handle_ABrokenCommand_IsAValidationFailureAndOpensNothing(GrantGameFolderAccessCommand command)
    {
        // Act
        Result<GameFolderGrantOutcome> result = await _sut.Handle(command, CancellationToken.None);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
        _grantor.DidNotReceive().Hold(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_AWholeFolderGrantAfterAGrantOfTheFileAlone_IsAFailureWhenTheFolderStillRefusesAFile()
    {
        // Arrange: the earlier grant lets the file pass, so only the folder shows that this grant did not land.
        _writeAccessChecker.CanWriteTo(Folder).Returns(false);

        // Act
        Result<GameFolderGrantOutcome> result = await Grant(GameFolderGrantScope.WholeFolder);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.GameFolderAccess.StillDeniedCode);
    }

    [Fact]
    public async Task Handle_AGrantOfTheFileAloneInAFolderThatRefusesAFile_IsGranted()
    {
        // Arrange
        _writeAccessChecker.CanWriteTo(Folder).Returns(false);

        // Act
        Result<GameFolderGrantOutcome> result = await Grant(GameFolderGrantScope.GameFileOnly);

        // Assert
        result.Value.ShouldBe(GameFolderGrantOutcome.Granted);
    }

    public GrantGameFolderAccessCommandHandlerTests()
    {
        _heldGameFile.Facts.Returns(Facts);
        _writeAccessChecker.CanWriteTo(Folder).Returns(true);
        _heldGameFile.ReadTree().Returns(Result.Success(new GameFolderTree(IsOwnedByAdministrators: true, HoldsALink: false, Subfolders: [])));
        _heldGameFile.GrantAsync(Arg.Any<GameFolderGrantScope>(), Arg.Any<CancellationToken>()).Returns(Result.Success(0));
        _grantor.Hold(SavedPath).Returns(Result.Success(_heldGameFile));
        _sut = new GrantGameFolderAccessCommandHandler(
            _writeAccessChecker,
            _grantor,
            new GameFolderGuard(_writeAccessChecker, NullLogger<GameFolderGuard>.Instance),
            new GrantGameFolderAccessCommandValidator(),
            _loggerFactory.CreateLogger<GrantGameFolderAccessCommandHandler>());
    }

    private ValueTask<Result<GameFolderGrantOutcome>> Grant(GameFolderGrantScope scope = GameFolderGrantScope.WholeFolder) =>
        _sut.Handle(new GrantGameFolderAccessCommand(SavedPath, Folder, scope), CancellationToken.None);
}

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class CheckGameFolderAccessQueryHandlerTests : IDisposable
{
    private const string SavedPath = @"D:\link\client_local_English.dat";

    private const string Folder = @"C:\Program Files (x86)\LOTRO";

    private static readonly GameFolderFacts Facts =
        new(Folder + @"\client_local_English.dat", @"C:\Windows", HasLauncher: true);

    private static readonly GameFolderTree Tree = new(IsOwnedByAdministrators: true, HoldsALink: false, Subfolders: []);

    private readonly IWriteAccessChecker _writeAccessChecker = Substitute.For<IWriteAccessChecker>();
    private readonly IGameFolderGrantor _grantor = Substitute.For<IGameFolderGrantor>();
    private readonly IHeldGameFile _heldGameFile = Substitute.For<IHeldGameFile>();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly CheckGameFolderAccessQueryHandler _sut;

    public void Dispose()
    {
        _heldGameFile.Dispose();
        _loggerFactory.Dispose();
    }

    [Fact]
    public async Task Handle_NullQuery_Throws()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => _sut.Handle(null!, CancellationToken.None).AsTask());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Handle_NoPath_IsAValidationFailure(string path)
    {
        // Act
        Result<GameFolderAccessResponse> result = await Check(path);

        // Assert
        result.Error.Type.ShouldBe(ErrorType.Validation);
    }

    [Theory]
    [InlineData(DatFileWriteRefusal.None)]
    [InlineData(DatFileWriteRefusal.ReadOnly)]
    [InlineData(DatFileWriteRefusal.InUse)]
    [InlineData(DatFileWriteRefusal.NotFound)]
    [InlineData(DatFileWriteRefusal.Other)]
    public async Task Handle_TheRightsAreNotTheProblem_AsksNothing(DatFileWriteRefusal refusal)
    {
        // Arrange
        _writeAccessChecker.CheckFile(SavedPath).Returns(new DatFileWriteCheck(refusal));

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.NotNeeded);
    }

    [Fact]
    public async Task Handle_AProtectedGameFolder_AsksAboutTheRealFolderBehindTheSavedPath()
    {
        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.ConsentNeeded(Folder));
        _heldGameFile.Received(1).Dispose();
    }

    [Fact]
    public async Task Handle_AFolderThePolicyRefuses_RefusesItWithAWarningAndWritesNoTestFileThere()
    {
        // Arrange
        _heldGameFile.ReadTree().Returns(Result.Success(Tree with { IsOwnedByAdministrators = false }));

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.Refused(Folder));
        _loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        _writeAccessChecker.DidNotReceive().CanAddTo(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_ThePlayerCanCreateFilesInTheFolder_RefusesIt()
    {
        // Arrange: any program could have put the game's two files there, as in C:\ProgramData.
        _writeAccessChecker.CanAddTo(Folder).Returns(true);

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.Refused(Folder));
    }

    [Fact]
    public async Task Handle_ThePlayerCanAddToAFolderDeepInside_RefusesIt()
    {
        // Arrange: a grant of the whole folder reaches that folder too, and a hard link put there with it.
        const string deep = Folder + @"\screenshots\old";
        _heldGameFile.ReadTree().Returns(Result.Success(Tree with { Subfolders = [Folder + @"\screenshots", deep] }));
        _writeAccessChecker.CanAddTo(deep).Returns(true);

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.Refused(Folder));
    }

    [Fact]
    public async Task Handle_AFolderInsideCannotBeRead_RefusesItWithAWarningAndTriesNothing()
    {
        // Arrange: what a grant of the whole folder would reach is not known.
        _heldGameFile.ReadTree().Returns(
            Result.Failure<GameFolderTree>(DomainErrors.GameFolderAccess.TreeUnreadable(Folder, "denied")));

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.Refused(Folder));
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Level == LogLevel.Warning);
        _loggerFactory.Entries.ShouldContain(entry => entry.Message.Contains("denied"));
        _writeAccessChecker.DidNotReceive().CanAddTo(Arg.Any<string>());
    }

    [Fact]
    public async Task Handle_APathTheRulesRefuse_ReadsNoFolderInside()
    {
        // Arrange: a large tree takes long to walk, and a path refused by its rules needs no walk.
        _heldGameFile.Facts.Returns(Facts with { GameFilePath = @"C:\client_local_English.dat" });

        // Act
        await Check(SavedPath);

        // Assert
        _heldGameFile.DidNotReceive().ReadTree();
    }

    [Fact]
    public async Task Handle_AGameFileThatCannotBeRead_LeavesTheMessageToThePatch()
    {
        // Arrange
        _grantor.Hold(SavedPath).Returns(
            Result.Failure<IHeldGameFile>(DomainErrors.GameFolderAccess.GameFileUnreadable(SavedPath, "denied")));

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.NotNeeded);
    }

    [Fact]
    public async Task Handle_ACleanStartWhereTheAppCanAddAFile_AsksNothing()
    {
        // Arrange
        _writeAccessChecker.CanWriteTo(Folder).Returns(true);

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath, GameFolderAccessNeed.WholeFolder);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.NotNeeded);
    }

    [Fact]
    public async Task Handle_ACleanStartAfterAGrantOfTheFileAlone_AsksAboutTheWholeFolder()
    {
        // Arrange: the patch could write, but a rename adds a file to the folder (spec 0022).
        _writeAccessChecker.CheckFile(SavedPath).Returns(new DatFileWriteCheck(DatFileWriteRefusal.None));

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath, GameFolderAccessNeed.WholeFolder);

        // Assert
        result.Value.ShouldBe(GameFolderAccessResponse.ConsentNeeded(Folder));
    }

    [Fact]
    public async Task Handle_ACleanStartInAFolderThePathRulesRefuse_RefusesItAndWritesNoTestFileThere()
    {
        // Arrange
        _heldGameFile.Facts.Returns(Facts with { GameFilePath = @"C:\client_local_English.dat" });

        // Act
        Result<GameFolderAccessResponse> result = await Check(SavedPath, GameFolderAccessNeed.WholeFolder);

        // Assert
        result.Value.State.ShouldBe(GameFolderAccessState.Refused);
        _writeAccessChecker.DidNotReceive().CanWriteTo(Arg.Any<string>());
    }

    public CheckGameFolderAccessQueryHandlerTests()
    {
        _writeAccessChecker.CheckFile(SavedPath).Returns(new DatFileWriteCheck(DatFileWriteRefusal.AccessDenied));
        _heldGameFile.Facts.Returns(Facts);
        _heldGameFile.ReadTree().Returns(Result.Success(Tree));
        _grantor.Hold(SavedPath).Returns(Result.Success(_heldGameFile));
        _sut = new CheckGameFolderAccessQueryHandler(
            _writeAccessChecker,
            _grantor,
            new GameFolderGuard(_writeAccessChecker, _loggerFactory.CreateLogger<GameFolderGuard>()),
            _loggerFactory.CreateLogger<CheckGameFolderAccessQueryHandler>());
    }

    private ValueTask<Result<GameFolderAccessResponse>> Check(string path, GameFolderAccessNeed need = GameFolderAccessNeed.GameFile) =>
        _sut.Handle(new CheckGameFolderAccessQuery(path, need), CancellationToken.None);
}

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.DesktopApp.Presentation.Uninstall;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The uninstaller's question „Przywrócić angielską wersję gry?” (spec 0022): when it asks, what it settles
/// first, and what each answer does. The handlers are stubbed; the message boxes are two delegates.
/// </summary>
public sealed class EnglishRestoreQuestionTests
{
    private static readonly string SetAsidePath = Path.Combine(ViewModelBuilder.SavedGameFolder, DatFileConstants.SetAsideDatFileName);

    private readonly ViewModelBuilder _builder = ViewModelBuilder.WithASavedGame();

    private readonly IQueryHandler<FindEnglishRestoreQuery, Result<bool>> _findHandler =
        Substitute.For<IQueryHandler<FindEnglishRestoreQuery, Result<bool>>>();

    private readonly ICommandHandler<RestoreEnglishCommand, Result> _restoreHandler =
        Substitute.For<ICommandHandler<RestoreEnglishCommand, Result>>();

    private readonly List<string> _questions = [];

    private readonly List<string> _warnings = [];

    private bool _answer;

    [Fact]
    public async Task RunAsync_AGameOfOurs_AsksWithTheFolderAndTakDeletesItsFile()
    {
        // Arrange
        _answer = true;

        // Act
        await RunAsync();

        // Assert
        _questions.ShouldHaveSingleItem().ShouldStartWith(
            $"Przywrócić angielską wersję gry?\n\nFolder gry: {ViewModelBuilder.SavedGameFolder}\n\n");
        await _restoreHandler.Received(1).Handle(
            new RestoreEnglishCommand(ViewModelBuilder.SavedDatFilePath, ViewModelBuilder.GameFiles), Arg.Any<CancellationToken>());
        _warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task RunAsync_Nie_ChangesNothing()
    {
        // Act
        await RunAsync();

        // Assert
        _questions.ShouldHaveSingleItem();
        await _restoreHandler.DidNotReceive().Handle(Arg.Any<RestoreEnglishCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_NothingOfOursInTheFolder_AsksNothing()
    {
        // Arrange
        _findHandler.Handle(Arg.Any<FindEnglishRestoreQuery>(), Arg.Any<CancellationToken>()).Returns(Result.Success(false));

        // Act
        await RunAsync();

        // Assert
        _questions.ShouldBeEmpty();
        await _builder.SettleHandler.DidNotReceive().Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Gone")]
    [InlineData("Bad\0Name")]
    public async Task RunAsync_ASavedFolderThatHoldsNoGame_AsksNothingAndTouchesNothing(string? folderName)
    {
        // Arrange: config.json is input from outside (ADR-0067 §7), and a hand edit can name any folder.
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(
            gameFolder: folderName is null ? null : ViewModelBuilder.Rooted(folderName));

        // Act
        await RunAsync();

        // Assert
        _questions.ShouldBeEmpty();
        _warnings.ShouldBeEmpty();
        await _findHandler.DidNotReceive().Handle(Arg.Any<FindEnglishRestoreQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_TheGameRuns_SaysSoAndSettlesNothing()
    {
        // Arrange
        _builder.ProcessDetector.IsLotroRunning().Returns(true);

        // Act
        await RunAsync();

        // Assert
        _warnings.ShouldBe([EnglishRestoreTexts.GameRunning]);
        _questions.ShouldBeEmpty();
        await _builder.SettleHandler.DidNotReceive().Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunAsync_ACleanStartLeftHalfWay_SettlesItBeforeItAsks()
    {
        // Arrange: switch off, one „Graj”, then the uninstall; the launcher's new file is whole, so nothing is left to ask.
        _findHandler.Handle(Arg.Any<FindEnglishRestoreQuery>(), Arg.Any<CancellationToken>()).Returns(Result.Success(true), Result.Success(false));
        _builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(CleanStartSettlement.Settled));

        // Act
        await RunAsync();

        // Assert
        await _builder.SettleHandler.Received(1).Handle(
            new SettleCleanStartCommand(ViewModelBuilder.SavedDatFilePath, ViewModelBuilder.GameFiles), Arg.Any<CancellationToken>());
        _questions.ShouldBeEmpty();
        _warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task RunAsync_AnOldFileLeftNextToACleanGameFile_TriesItsDeleteAndAsksNothing()
    {
        // Arrange: an earlier settle kept the launcher's file and could not delete the old one; no „Graj” comes after this.
        _findHandler.Handle(Arg.Any<FindEnglishRestoreQuery>(), Arg.Any<CancellationToken>()).Returns(Result.Success(false));
        _builder.Files.Add(SetAsidePath);
        _builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(CleanStartSettlement.Settled));

        // Act
        await RunAsync();

        // Assert
        await _builder.SettleHandler.Received(1).Handle(
            new SettleCleanStartCommand(ViewModelBuilder.SavedDatFilePath, ViewModelBuilder.GameFiles), Arg.Any<CancellationToken>());
        _questions.ShouldBeEmpty();
        _warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task RunAsync_TheOldFileStillCannotBeDeleted_NamesItAndAsksNothing()
    {
        // Arrange
        _builder.Files.Add(SetAsidePath);
        _builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(CleanStartSettlement.SettledOldFileKept));

        // Act
        await RunAsync();

        // Assert: the 2 GB stay, so the player must know which file to delete.
        _warnings.ShouldBe([EnglishRestoreTexts.OldFileKept(SetAsidePath)]);
        _questions.ShouldBeEmpty();
    }

    [Fact]
    public async Task RunAsync_TheLauncherIsStillWriting_SaysSoAndAsksNothing()
    {
        // Arrange
        _builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(CleanStartSettlement.NotFinished));

        // Act
        await RunAsync();

        // Assert
        _warnings.ShouldBe([EnglishRestoreTexts.LauncherStillWriting]);
        _questions.ShouldBeEmpty();
    }

    [Fact]
    public async Task RunAsync_TheSettleFails_SaysSoAndAsksNothing()
    {
        // Arrange
        _builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<CleanStartSettlement>(DomainErrors.CleanStart.FileSystemError(ViewModelBuilder.SavedDatFilePath, "locked")));

        // Act
        await RunAsync();

        // Assert
        _warnings.ShouldBe([EnglishRestoreTexts.Failed(ViewModelBuilder.SavedGameFolder)]);
        _questions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_TakFails_SaysWhy(bool gameStarted)
    {
        // Arrange
        _answer = true;
        _restoreHandler.Handle(Arg.Any<RestoreEnglishCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Failure(gameStarted
            ? DomainErrors.GameLaunch.GameAlreadyRunning
            : DomainErrors.CleanStart.AccessDenied(ViewModelBuilder.SavedDatFilePath, "denied")));

        // Act
        await RunAsync();

        // Assert
        _warnings.ShouldBe([gameStarted ? EnglishRestoreTexts.GameRunning : EnglishRestoreTexts.Failed(ViewModelBuilder.SavedGameFolder)]);
    }

    [Fact]
    public void Argument_TheUninstallersFlag_IsTheOneTheInstallerPasses()
    {
        // Assert: DesktopAppUninstallArgumentTests holds it against installer/LotroPoPolsku.iss itself.
        EnglishRestoreQuestion.Argument.ShouldBe("/restore-english");
    }

    public EnglishRestoreQuestionTests()
    {
        _findHandler.Handle(Arg.Any<FindEnglishRestoreQuery>(), Arg.Any<CancellationToken>()).Returns(Result.Success(true));
        _restoreHandler.Handle(Arg.Any<RestoreEnglishCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
    }

    private Task RunAsync() =>
        new EnglishRestoreQuestion(
                _builder.Store,
                _builder.Workspace,
                _builder.Files,
                _builder.ProcessDetector,
                _findHandler,
                _builder.SettleHandler,
                _restoreHandler)
            .RunAsync(
                question =>
                {
                    _questions.Add(question);
                    return _answer;
                },
                _warnings.Add);
}

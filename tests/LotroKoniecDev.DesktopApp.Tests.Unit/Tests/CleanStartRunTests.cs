using Avalonia.Threading;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// „Graj” with „Spolszczenie” off, and after „Napraw teksty” (spec 0022): the game file is set aside, the launcher
/// makes a clean English one, and the next „Graj” settles it. The handlers and the files are stubbed.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class CleanStartRunTests
{
    private const string ProtectedFolder = @"C:\Program Files (x86)\LOTRO";

    private static readonly string SetAsidePath = Path.Combine(ViewModelBuilder.SavedGameFolder, DatFileConstants.SetAsideDatFileName);

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task PlayAsync_TurnedOffOnAPolishGame_SetsTheGameFileAsideAndStartsOnlyTheLauncher()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: false);

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: no download and no patch, the launcher starts from the folder, as the game file is renamed.
        run.Status.ShouldBe(
            "Spolszczenie wyłączone. Uruchomiono launcher gry: pobierze teraz angielski plik z tekstami gry, " +
            "a potem możesz grać po angielsku.");
        builder.CleanStartFiles.Received(1).SetAside(ViewModelBuilder.SavedDatFilePath);
        await builder.StartLauncherHandler.Received(1).Handle(
            new StartLauncherCommand(ViewModelBuilder.SavedGameFolder), Arg.Any<CancellationToken>());
        await builder.SyncHandler.DidNotReceive().Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TurnedOffOnACleanGame_OnlyStartsTheLauncher()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: false, IsClean: true));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Spolszczenie jest wyłączone. Uruchomiono launcher gry.");
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TurnedOffAndTheLauncherMadeNoNewFile_PutsTheOldOneBackAndMovesNothingAgain()
    {
        // Arrange: the owner decision of 2026-12-14. The handler put the old file back.
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        GivenSettlement(builder, CleanStartSettlement.PutBack);

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            $"{PatchAndPlayTexts.LauncherStartedTranslationOff} {PatchAndPlayTexts.CleanStartFailed(willRetry: true)}");
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
    }

    [Fact]
    public async Task PlayAsync_RepairRequested_SetsTheGameFileAsideAndAsksForASecondGraj()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(PatchAndPlayTexts.RepairStarted);
        builder.CleanStartFiles.Received(1).SetAside(ViewModelBuilder.SavedDatFilePath);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_OnAfterACleanStart_ForgetsTheCleanMarkAndPatches()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        GivenSettlement(builder, CleanStartSettlement.Settled);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 10)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: the mark goes before the patch, so a run cut short never leaves Polish marked as clean.
        run.Status.ShouldBe("Spolszczenie nałożone. Uruchomiono launcher gry.");
        builder.CleanStartFiles.Received(1).ForgetCleanGameFile(ViewModelBuilder.GameFiles);
    }

    [Fact]
    public async Task PlayAsync_OnWithACleanGameAndNoTranslationFile_KeepsTheCleanMark()
    {
        // Arrange: the game file stays clean English, so a later switch-off needs no second 2 GB download.
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: false, IsClean: true));
        builder.Workspace.UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError(ViewModelBuilder.WorkingTranslationFilePath, "disk full")));

        // Act
        await PlayAsync(builder);

        // Assert
        builder.CleanStartFiles.DidNotReceive().ForgetCleanGameFile(Arg.Any<DesktopPatchFiles>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(CleanStartSettlement.NotFinished)]
    [InlineData(CleanStartSettlement.SettledOldFileKept)]
    public async Task PlayAsync_ANewFileThatCannotBePatchedYet_StartsOnlyTheLauncher(CleanStartSettlement settlement)
    {
        // Arrange: the app never patches while a file is set aside.
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        GivenSettlement(builder, settlement);

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(settlement is CleanStartSettlement.NotFinished
            ? PatchAndPlayTexts.CleanStartNotFinished
            : PatchAndPlayTexts.CleanStartOldFileKept);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
    }

    [Fact]
    public async Task PlayAsync_TheSettleFails_StopsWithAReportAndStartsNothing()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<CleanStartSettlement>(DomainErrors.CleanStart.FileSystemError(SetAsidePath, "locked")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe($"{PatchAndPlayTexts.CleanStartSettleFailed} {PatchAndPlayTexts.LogHint}");
        run.IsReportOffered.ShouldBeTrue();
        await builder.StartLauncherHandler.DidNotReceive().Handle(Arg.Any<StartLauncherCommand>(), Arg.Any<CancellationToken>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_WindowsRefusesAMoveTheAppHadNothingToAskAbout_PlaysInPolishAndNamesTheFolder()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CleanStartFiles.SetAside(ViewModelBuilder.SavedDatFilePath)
            .Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(ViewModelBuilder.SavedDatFilePath, "denied")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: no question will come at the next „Graj” either, so the folder itself is the cause.
        run.Status.ShouldBe(
            $"{PatchAndPlayTexts.LauncherStartedTranslationOff} " +
            PatchAndPlayTexts.CleanStartFolderRefused(ViewModelBuilder.SavedGameFolder, translationEnabled: false));
    }

    [Fact]
    public async Task PlayAsync_TheMoveFailsForAnotherReason_OffersAReport()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CleanStartFiles.SetAside(ViewModelBuilder.SavedDatFilePath)
            .Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(ViewModelBuilder.SavedDatFilePath, "disk error")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            $"{PatchAndPlayTexts.LauncherStartedTranslationOff} {PatchAndPlayTexts.SetAsideFailed(translationEnabled: false)} {PatchAndPlayTexts.LogHint}");
        run.IsReportOffered.ShouldBeTrue();
    }

    [Fact]
    public async Task PlayAsync_ACleanStartInAProtectedFolder_AsksOnlyForTheWholeFolder()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();

        (string? Question, bool FileOnlyOffered, bool FileOnlyClickable) asked = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);

                // Act
                Task play = viewModel.PlayAsync();
                await WaitForTheQuestion(viewModel);
                (string?, bool, bool) snapshot = (
                    viewModel.Access.QuestionText,
                    viewModel.Access.IsGameFileOnlyOffered,
                    viewModel.Access.AllowGameFileOnlyCommand.CanExecute(null));
                viewModel.Access.Withdraw();
                await play;
                return snapshot;
            },
            CancellationToken.None);

        // Assert: owner decision 1 of 2026-12-15.
        asked.Question.ShouldBe(GameFolderAccessTexts.CleanStartQuestion(ProtectedFolder));
        asked.FileOnlyOffered.ShouldBeFalse();
        asked.FileOnlyClickable.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayAsync_NotNowToACleanStart_MovesNothingAndStillStartsTheLauncher()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, viewModel => viewModel.Access.NotNowCommand);

        // Assert
        run.Status.ShouldBe(
            $"{PatchAndPlayTexts.LauncherStartedTranslationOff} {PatchAndPlayTexts.CleanStartNeedsWholeFolder(translationEnabled: false)}");
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
        await builder.GrantAccessHandler.DidNotReceive().Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheWholeFolderForACleanStart_GrantsItThenSetsTheGameFileAside()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.GrantAccessHandler.Handle(
                new GrantGameFolderAccessCommand(ViewModelBuilder.SavedDatFilePath, ProtectedFolder, GameFolderGrantScope.WholeFolder),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success(GameFolderGrantOutcome.Granted));

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, viewModel => viewModel.Access.AllowWholeFolderCommand);

        // Assert
        run.Status.ShouldBe(PatchAndPlayTexts.TranslationTurnedOff);
        builder.CleanStartFiles.Received(1).SetAside(ViewModelBuilder.SavedDatFilePath);
    }

    [Fact]
    public async Task PlayAsync_NoAtTheWindowsPromptForACleanStart_MovesNothing()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.GrantAccessHandler.Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(GameFolderGrantOutcome.PromptDeclined));

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, viewModel => viewModel.Access.AllowWholeFolderCommand);

        // Assert
        run.Status.ShouldBe(
            $"{PatchAndPlayTexts.LauncherStartedTranslationOff} {PatchAndPlayTexts.CleanStartNeedsWholeFolder(translationEnabled: false)}");
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
    }

    [Fact]
    public async Task PlayAsync_AFailedGrantForACleanStart_TriesTheMoveAndOffersAReport()
    {
        // Arrange: ProtectedGame's grant fails.
        ViewModelBuilder builder = ProtectedGame();
        builder.CleanStartFiles.SetAside(ViewModelBuilder.SavedDatFilePath)
            .Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(ViewModelBuilder.SavedDatFilePath, "denied")));

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, viewModel => viewModel.Access.AllowWholeFolderCommand);

        // Assert
        run.Status.ShouldBe(
            $"{PatchAndPlayTexts.LauncherStartedTranslationOff} {PatchAndPlayTexts.CleanStartNeedsWholeFolder(translationEnabled: false)} " +
            PatchAndPlayTexts.LogHint);
        run.IsReportOffered.ShouldBeTrue();
        builder.CleanStartFiles.Received(1).SetAside(ViewModelBuilder.SavedDatFilePath);
    }

    [Fact]
    public async Task PlayAsync_AFolderTheAppMayNotAskAbout_TriesTheMoveAndNamesTheFolderWhenWindowsRefuses()
    {
        // Arrange: a folder the guard refuses can still let the player write, so the move is tried.
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CheckAccessHandler.Handle(Arg.Any<CheckGameFolderAccessQuery>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(GameFolderAccessResponse.Refused(ProtectedFolder)));
        builder.CleanStartFiles.SetAside(ViewModelBuilder.SavedDatFilePath)
            .Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(ViewModelBuilder.SavedDatFilePath, "denied")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            $"{PatchAndPlayTexts.LauncherStartedTranslationOff} {PatchAndPlayTexts.CleanStartFolderRefused(ProtectedFolder, translationEnabled: false)}");
        builder.CleanStartFiles.Received(1).SetAside(ViewModelBuilder.SavedDatFilePath);
    }

    [Fact]
    public async Task PlayAsync_TurnedOffOnACleanGame_AsksNoRights()
    {
        // Arrange: the run writes nothing into the game folder.
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: false, IsClean: true));

        // Act
        await PlayAsync(builder);

        // Assert
        await builder.CheckAccessHandler.DidNotReceive().Handle(Arg.Any<CheckGameFolderAccessQuery>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayAsync_TurnedOffWithAFileAlreadySetAside_AsksNoRights(bool hasGameFile)
    {
        // Arrange: the second „Graj” of a clean start settles it; nothing is set aside again (spec 0022, P1).
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CleanStartFiles.Inspect(Arg.Any<string>())
            .Returns(ViewModelBuilder.GameFileOnly with { HasGameFile = hasGameFile, HasSetAside = true });
        GivenSettlement(builder, CleanStartSettlement.NotFinished);

        // Act
        await PlayAsync(builder);

        // Assert
        await builder.CheckAccessHandler.DidNotReceive().Handle(Arg.Any<CheckGameFolderAccessQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_ARepairWithAFileAlreadySetAside_AsksAboutTheGameFileNotTheWholeFolder()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        builder.CleanStartFiles.Inspect(Arg.Any<string>()).Returns(ViewModelBuilder.GameFileOnly with { HasSetAside = true });
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        GivenSettlement(builder, CleanStartSettlement.NotFinished);

        // Act
        await PlayAsync(builder);

        // Assert
        await builder.CheckAccessHandler.Received(1).Handle(
            new CheckGameFolderAccessQuery(ViewModelBuilder.SavedDatFilePath, GameFolderAccessNeed.GameFile), Arg.Any<CancellationToken>());
        await builder.CheckAccessHandler.DidNotReceive().Handle(
            new CheckGameFolderAccessQuery(ViewModelBuilder.SavedDatFilePath, GameFolderAccessNeed.WholeFolder), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheCleanMarkCannotBeDroppedBeforeAPatch_StopsWithAReport()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        builder.CleanStartFiles.ForgetCleanGameFile(Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(ViewModelBuilder.WorkingTranslationFilePath, "locked")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: a patch now would leave Polish marked as clean English.
        run.Status.ShouldBe($"{PatchAndPlayTexts.WorkspaceFailed} {PatchAndPlayTexts.LogHint}");
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheCleanMarkCannotBeDroppedBeforeAMove_MovesNothing()
    {
        // Arrange: the mark next to a file set aside would mean that a settle already kept a new file.
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: true));
        builder.CleanStartFiles.ForgetCleanGameFile(Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(ViewModelBuilder.WorkingTranslationFilePath, "locked")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
        run.IsReportOffered.ShouldBeTrue();
    }

    [Fact]
    public async Task PlayAsync_TheGameRuns_SettlesNothingAndMovesNothing()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.ProcessDetector.IsLotroRunning().Returns(true);

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(PatchAndPlayTexts.GameRunning);
        await builder.SettleHandler.DidNotReceive().Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>());
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
    }

    [Fact]
    public async Task PlayAsync_NotNowToARepair_PatchesAsUsualAndSaysTheOldTextsStay()
    {
        // Arrange: „Napraw teksty” waits, and the player does not give the whole folder this time.
        ViewModelBuilder builder = ProtectedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(gameFolder: ViewModelBuilder.SavedGameFolder, translationEnabled: true);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, viewModel => viewModel.Access.NotNowCommand);

        // Assert: the request stays for the next „Graj” (owner decision 1 of 2026-12-15).
        run.Status.ShouldBe($"{PatchAndPlayTexts.LauncherStarted} {PatchAndPlayTexts.CleanStartNeedsWholeFolder(translationEnabled: true)}");
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
        await builder.LaunchHandler.Received(1).Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_NotNowToARepairOfADamagedGameFile_DoesNotSendThePlayerToAHiddenButton()
    {
        // Arrange: while the repair waits, the settings show „Anuluj naprawę tekstów” in place of „Napraw teksty”.
        ViewModelBuilder builder = ProtectedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(gameFolder: ViewModelBuilder.SavedGameFolder, translationEnabled: true);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new GameLaunchingResponse(null, false, 0, IsGameFileDamaged: true)));

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, viewModel => viewModel.Access.NotNowCommand);

        // Assert
        run.Status.ShouldBe($"{PatchAndPlayTexts.LauncherStarted} {PatchAndPlayTexts.CleanStartNeedsWholeFolder(translationEnabled: true)}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayAsync_ADamagedGameFileWentBack_PointsToTheRepairOnlyWhenNoneWaits(bool isRepairWaiting)
    {
        // Arrange: the launcher made no whole new file, so the damaged one is back in the game folder.
        ViewModelBuilder builder = SavedGame(translationEnabled: true);
        GivenSettlement(builder, CleanStartSettlement.PutBack);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>())
            .Returns(new CleanStartMarks(IsRequested: isRepairWaiting, IsClean: false));
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new GameLaunchingResponse(null, false, 0, IsGameFileDamaged: true)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        string expected = $"{PatchAndPlayTexts.LauncherStarted} {PatchAndPlayTexts.CleanStartFailed(willRetry: isRepairWaiting)}";
        run.Status.ShouldBe(isRepairWaiting ? expected : $"{expected} {PatchAndPlayTexts.GameFileDamaged}");
    }

    [Fact]
    public async Task PlayAsync_TheGameStartedWhileWindowsAsked_MovesNothing()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.GrantAccessHandler.Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                builder.ProcessDetector.IsLotroRunning().Returns(true);
                return new ValueTask<Result<GameFolderGrantOutcome>>(Result.Success(GameFolderGrantOutcome.Granted));
            });

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, viewModel => viewModel.Access.AllowWholeFolderCommand);

        // Assert
        run.Status.ShouldBe(PatchAndPlayTexts.GameRunning);
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
        await builder.SettleHandler.DidNotReceive().Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TurnedOffInAFolderWithoutTheLauncher_KeepsTheGameFileInPlace()
    {
        // Arrange: only the launcher makes the new file.
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CleanStartFiles.Inspect(Arg.Any<string>()).Returns(ViewModelBuilder.GameFileOnly with { HasLauncher = false });

        // Act
        await PlayAsync(builder);

        // Assert
        builder.CleanStartFiles.DidNotReceive().SetAside(Arg.Any<string>());
    }

    [Fact]
    public async Task PlayAsync_TheLauncherDoesNotStartAfterTheMove_SaysSo()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.StartLauncherHandler.Handle(Arg.Any<StartLauncherCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(DomainErrors.GameLaunch.LauncherNotFound(ViewModelBuilder.SavedGameFolder)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: the file set aside waits for the next „Graj”, which puts it back when nothing new came.
        run.Status.ShouldBe(PatchAndPlayTexts.LauncherNotFound);
    }

    [Fact]
    public async Task PlayAsync_AfterACrashWithOnlyTheFileSetAside_SettlesIt()
    {
        // Arrange: the app closed between the move and the launcher's new file, so the folder holds only the old one.
        ViewModelBuilder builder = new();
        builder.Files.Add(SetAsidePath);
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(gameFolder: ViewModelBuilder.SavedGameFolder);
        GivenSettlement(builder, CleanStartSettlement.PutBack);

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: no first-run panel and no "game file missing"; the old file went back and the game starts.
        run.Status.ShouldBe($"{PatchAndPlayTexts.LauncherStarted} {PatchAndPlayTexts.CleanStartFailed(willRetry: false)}");
        await builder.SettleHandler.Received(1).Handle(
            new SettleCleanStartCommand(ViewModelBuilder.SavedDatFilePath, ViewModelBuilder.GameFiles), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RepairRequest_WhileTheQuestionIsOpen_WithdrawsIt()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();

        (bool PanelVisible, string Status) after = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task play = viewModel.PlayAsync();
                await WaitForTheQuestion(viewModel);

                // Act: „Napraw teksty” in the settings window, which may change what the run needs.
                builder.CleanStarts.Request(ViewModelBuilder.SavedDatFilePath);
                await play;
                Dispatcher.UIThread.RunJobs();
                return (viewModel.Access.IsPanelVisible, viewModel.StatusText);
            },
            CancellationToken.None);

        // Assert
        after.PanelVisible.ShouldBeFalse();
        after.Status.ShouldBe(PatchAndPlayTexts.Ready);
    }

    [Fact]
    public async Task RepairWithdrawal_WhileTheQuestionIsOpen_WithdrawsIt()
    {
        // Arrange: the question is about the clean start that „Napraw teksty” asked for.
        ViewModelBuilder builder = ProtectedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(gameFolder: ViewModelBuilder.SavedGameFolder, translationEnabled: true);
        builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));

        (bool PanelVisible, string Status) after = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task play = viewModel.PlayAsync();
                await WaitForTheQuestion(viewModel);

                // Act: „Anuluj naprawę tekstów” in the settings window, after which the run needs other rights.
                builder.CleanStarts.Withdraw(ViewModelBuilder.SavedDatFilePath);
                await play;
                Dispatcher.UIThread.RunJobs();
                return (viewModel.Access.IsPanelVisible, viewModel.StatusText);
            },
            CancellationToken.None);

        // Assert
        after.PanelVisible.ShouldBeFalse();
        after.Status.ShouldBe(PatchAndPlayTexts.Ready);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task IsTranslationOff_TheSavedSwitch_ShowsTheLineOnlyWhenOff(bool translationEnabled, bool expected)
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled);

        // Act
        bool isOff = await _fixture.Session.Dispatch(() => Create(builder).IsTranslationOff, CancellationToken.None);

        // Assert
        isOff.ShouldBe(expected);
    }

    [Fact]
    public async Task IsTranslationOff_AfterASaveThatTurnsItOff_TellsTheWindow()
    {
        // Arrange
        ViewModelBuilder builder = SavedGame(translationEnabled: true);

        (bool IsOff, bool Told) after = await _fixture.Session.Dispatch(
            () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                bool told = false;
                viewModel.PropertyChanged += (_, e) => told |= e.PropertyName == nameof(PatchAndPlayViewModel.IsTranslationOff);

                // Act
                builder.Store.Save(builder.Store.Current with { TranslationEnabled = false });
                return (viewModel.IsTranslationOff, told);
            },
            CancellationToken.None);

        // Assert
        after.IsOff.ShouldBeTrue();
        after.Told.ShouldBeTrue();
    }

    public CleanStartRunTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static ViewModelBuilder SavedGame(bool translationEnabled)
    {
        ViewModelBuilder builder = new();
        builder.Files.AddGame(ViewModelBuilder.SavedGameFolder);
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(
            gameFolder: ViewModelBuilder.SavedGameFolder, translationEnabled: translationEnabled);
        return builder;
    }

    /// <summary>The switch is off on a Polish game in a folder Windows protects, so the run asks for the whole folder.</summary>
    private static ViewModelBuilder ProtectedGame()
    {
        ViewModelBuilder builder = SavedGame(translationEnabled: false);
        builder.CheckAccessHandler.Handle(
                new CheckGameFolderAccessQuery(ViewModelBuilder.SavedDatFilePath, GameFolderAccessNeed.WholeFolder),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success(GameFolderAccessResponse.ConsentNeeded(ProtectedFolder)));
        builder.GrantAccessHandler.Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<GameFolderGrantOutcome>(Error.Failure("Test.WrongCommand", "not the expected command")));
        return builder;
    }

    private static void GivenSettlement(ViewModelBuilder builder, CleanStartSettlement settlement) =>
        builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(settlement));

    private static PatchAndPlayViewModel Create(ViewModelBuilder builder)
    {
        builder.Store.Load();
        return builder.PatchAndPlay(builder.GameFolder());
    }

    private Task<RunResult> PlayAsync(ViewModelBuilder builder) =>
        _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                Dispatcher.UIThread.RunJobs();
                return new RunResult(viewModel.StatusText, viewModel.Report.IsVisible);
            },
            CancellationToken.None);

    private Task<RunResult> PlayAndAnswerAsync(ViewModelBuilder builder, Func<PatchAndPlayViewModel, DelegateCommand> button) =>
        _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task play = viewModel.PlayAsync();
                await WaitForTheQuestion(viewModel);
                button(viewModel).Execute(null);
                await play;
                Dispatcher.UIThread.RunJobs();
                return new RunResult(viewModel.StatusText, viewModel.Report.IsVisible);
            },
            CancellationToken.None);

    private static async Task WaitForTheQuestion(PatchAndPlayViewModel viewModel)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!viewModel.Access.IsPanelVisible)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The app did not ask about the game folder.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20));
            Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed record RunResult(string Status, bool IsReportOffered);
}

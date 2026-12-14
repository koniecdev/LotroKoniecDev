using Avalonia.Threading;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// „Graj” when Windows protects the game folder (#1707): the question comes before the run, and after a "no"
/// the run goes on as far as it can.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class GameFolderAccessTests
{
    private const string Folder = @"C:\Program Files (x86)\LOTRO";

    private const string DeclinedText =
        "Spolszczenie nie zostało nałożone, bo program nie może zmienić pliku z tekstami gry. " +
        "Kliknij „Graj” jeszcze raz i wybierz, co wolno zmieniać.";

    private const string FailedGrantText =
        @"Program nadal nie może zmienić pliku C:\Program Files (x86)\LOTRO\client_local_English.dat, więc spolszczenie nie " +
        "zostało nałożone. Sprawdź, czy nie blokuje go program antywirusowy. " +
        @"Szczegóły są w pliku data\LotroPoPolsku.log w folderze programu.";

    private const string RefusedText =
        @"Spolszczenie nie zostało nałożone, bo program nie może zmienić pliku z tekstami gry w folderze C:\Program Files (x86)\LOTRO. " +
        "Sprawdź, czy nie blokuje go program antywirusowy. " +
        @"Jeśli nie, skopiuj grę do zwykłego folderu, na przykład C:\Games\LOTRO, i wybierz go w „Ustawieniach”.";

    private const string RepairNotPossibleText =
        "Uruchomiono launcher gry, ale część tekstów będzie po angielsku, bo program nie może zmienić pliku z tekstami gry.";

    private static readonly Result<GameLaunchingResponse> PatchFailed =
        Result.Failure<GameLaunchingResponse>(DomainErrors.GameLaunch.RepatchFailed("WriteAccessDenied"));

    private static readonly Result<GameLaunchingResponse> RepairFailed =
        Result.Success(new GameLaunchingResponse(null, false, 0, WipedSubFileCount: 2, RepairFailure: "WriteAccessDenied"));

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task PlayAsync_AProtectedFolder_AsksWithTheFolderAndHoldsNothingWhileItWaits()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();

        AskingSnapshot asking = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);

                // Act
                Task play = viewModel.PlayAsync();
                await WaitForTheQuestion(viewModel);
                AskingSnapshot snapshot = new(
                    viewModel.Access.QuestionText,
                    viewModel.StatusText,
                    viewModel.RefuseClose(),
                    viewModel.HoldSessionEnd(),
                    builder.Gate.IsBusy,
                    viewModel.PlayCommand.CanExecute(null),
                    builder.Progress.IsIndeterminate,
                    builder.SessionEndHold.ReceivedCalls().Any());

                viewModel.Access.Withdraw();
                await play;
                return snapshot;
            },
            CancellationToken.None);

        // Assert: the player may take any time, so closing the app and a Windows shutdown must work.
        asking.Question.ShouldBe(
            "Gra jest w folderze chronionym przez Windows, więc program nie może zmienić pliku z tekstami gry " +
            @"i nałożyć spolszczenia. Folder gry: C:\Program Files (x86)\LOTRO. Wybierz, co wolno będzie zmieniać. " +
            "Potem Windows zapyta o zgodę administratora.");
        asking.Status.ShouldBe("Czekam na Twój wybór.");
        asking.CloseRefused.ShouldBeFalse();
        asking.SessionEndHeld.ShouldBeFalse();
        asking.GateBusy.ShouldBeFalse();
        asking.CanPlay.ShouldBeFalse();
        asking.BarMoving.ShouldBeFalse();
        asking.SessionEndTouched.ShouldBeFalse();
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(GameFolderAccessAnswer.WholeFolder, GameFolderGrantScope.WholeFolder)]
    [InlineData(GameFolderAccessAnswer.GameFileOnly, GameFolderGrantScope.GameFileOnly)]
    public async Task PlayAsync_ThePlayerAllowsIt_GivesExactlyThoseRightsAndThenPatches(
        GameFolderAccessAnswer answer, GameFolderGrantScope expectedScope)
    {
        // Arrange: the launch answers only after the expected grant.
        ViewModelBuilder builder = ProtectedGame();
        bool isGranted = false;
        builder.GrantAccessHandler.Handle(
                new GrantGameFolderAccessCommand(ViewModelBuilder.SavedDatFilePath, Folder, expectedScope), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                isGranted = true;
                return Result.Success(GameFolderGrantOutcome.Granted);
            });
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => isGranted
                ? Result.Success(new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 10))
                : PatchFailed);

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, answer);

        // Assert
        run.Status.ShouldBe("Spolszczenie nałożone. Uruchomiono launcher gry.");
        run.IsPanelVisible.ShouldBeFalse();
        run.CanStartAgain.ShouldBeTrue();
        run.IsReportOffered.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayAsync_NotNowAndThePatchNeedsTheFile_SaysWhyWithNoReport()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(PatchFailed);

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, GameFolderAccessAnswer.NotNow);

        // Assert
        run.Status.ShouldBe(DeclinedText);
        run.Percent.ShouldBe(0);
        run.IsReportOffered.ShouldBeFalse();
        run.CanStartAgain.ShouldBeTrue();
        await builder.GrantAccessHandler.DidNotReceive().Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_NotNowAndNothingHasToBeWritten_StartsTheLauncherAsAlways()
    {
        // Arrange: the default launch applies nothing and starts the launcher.
        ViewModelBuilder builder = ProtectedGame();

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, GameFolderAccessAnswer.NotNow);

        // Assert
        run.Status.ShouldBe("Uruchomiono launcher gry.");
        run.Percent.ShouldBe(100);
    }

    [Fact]
    public async Task PlayAsync_NotNowAndARepairWasNeeded_SaysWhyPartOfTheGameIsInEnglish()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(RepairFailed);

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, GameFolderAccessAnswer.NotNow);

        // Assert
        run.Status.ShouldBe(RepairNotPossibleText);
        run.IsReportOffered.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayAsync_TheWindowsPromptIsRefused_CountsAsNotNow()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.GrantAccessHandler.Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(GameFolderGrantOutcome.PromptDeclined));
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(PatchFailed);

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, GameFolderAccessAnswer.WholeFolder);

        // Assert
        run.Status.ShouldBe(DeclinedText);
        run.IsReportOffered.ShouldBeFalse();
    }

    public static TheoryData<Result<GameLaunchingResponse>, string> LaunchesAfterAFailedGrant() => new()
    {
        { PatchFailed, FailedGrantText },
        { RepairFailed, $@"{RepairNotPossibleText} Szczegóły są w pliku data\LotroPoPolsku.log w folderze programu." }
    };

    [Theory]
    [MemberData(nameof(LaunchesAfterAFailedGrant))]
    public async Task PlayAsync_TheGrantFails_SaysSoAndOffersAReportOfTheGrant(
        Result<GameLaunchingResponse> launch, string expectedStatus)
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.GrantAccessHandler.Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<GameFolderGrantOutcome>(DomainErrors.GameFolderAccess.StillDenied(Folder, 0)));
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(launch);

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, GameFolderAccessAnswer.WholeFolder);

        // Assert: the patch fails after the grant, and the report must still name the grant.
        run.Status.ShouldBe(expectedStatus);
        run.IsReportOffered.ShouldBeTrue();
        run.ReportText.ShouldNotBeNull().ShouldContain(DomainErrors.GameFolderAccess.StillDeniedCode);
    }

    [Theory]
    [InlineData(GameFolderAccessAnswer.WholeFolder, DatFileWriteRefusal.None)]
    [InlineData(GameFolderAccessAnswer.NotNow, DatFileWriteRefusal.None)]
    [InlineData(GameFolderAccessAnswer.NotNow, DatFileWriteRefusal.InUse)]
    public async Task PlayAsync_AnotherReasonStopsThePatch_KeepsItsOwnTextAndReport(
        GameFolderAccessAnswer answer, DatFileWriteRefusal refusalAfterTheRun)
    {
        // Arrange: after the run Windows no longer refuses the write because of the rights.
        ViewModelBuilder builder = ProtectedGame();
        builder.WriteAccessChecker.CheckFile(ViewModelBuilder.SavedDatFilePath).Returns(new DatFileWriteCheck(refusalAfterTheRun));
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(PatchFailed);

        // Act
        RunResult run = await PlayAndAnswerAsync(builder, answer);

        // Assert
        run.Status.ShouldBe(@"Nie udało się nałożyć spolszczenia. Szczegóły są w pliku data\LotroPoPolsku.log w folderze programu.");
        run.IsReportOffered.ShouldBeTrue();
        run.ReportText.ShouldNotBeNull().ShouldContain(DomainErrors.GameLaunch.RepatchFailedCode);
    }

    public static TheoryData<Result<GameLaunchingResponse>, string> LaunchesInARefusedFolder() => new()
    {
        { PatchFailed, RefusedText },
        { RepairFailed, RepairNotPossibleText }
    };

    [Theory]
    [MemberData(nameof(LaunchesInARefusedFolder))]
    public async Task PlayAsync_AFolderTheAppMayNotOpen_AsksNothingAndSaysWhatToDo(
        Result<GameLaunchingResponse> launch, string expectedStatus)
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame(GameFolderAccessResponse.Refused(Folder));
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(launch);

        // Act
        RunResult run = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                return Snapshot(builder, viewModel);
            },
            CancellationToken.None);

        // Assert
        run.Status.ShouldBe(expectedStatus);
        run.IsPanelVisible.ShouldBeFalse();
        run.IsReportOffered.ShouldBeFalse();
        await builder.GrantAccessHandler.DidNotReceive().Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheSettingsAreSavedInsteadOfAnAnswer_TakesTheQuestionBackAndRunsNothing()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();

        // Act
        RunResult run = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task play = viewModel.PlayAsync();
                await WaitForTheQuestion(viewModel);
                builder.Store.Save(builder.Store.Current);
                await play;
                return Snapshot(builder, viewModel);
            },
            CancellationToken.None);

        // Assert: the question named a folder that may no longer be the saved one.
        run.IsPanelVisible.ShouldBeFalse();
        run.Status.ShouldBe("Gotowe.");
        run.CanStartAgain.ShouldBeTrue();
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheRightsAreGoneAgain_AsksAgain()
    {
        // Arrange: the launcher made the text file again after the file-only choice, so it has no rights.
        ViewModelBuilder builder = ProtectedGame();

        bool askedAgain = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await AnswerAsync(viewModel, GameFolderAccessAnswer.GameFileOnly);
                builder.ProcessDetector.IsLotroRunning().Returns(false);

                // Act: the player closed the launcher and the game.
                Task second = viewModel.PlayAsync();
                await WaitForTheQuestion(viewModel);
                bool visible = viewModel.Access.IsPanelVisible;
                viewModel.Access.Withdraw();
                await second;
                return visible;
            },
            CancellationToken.None);

        // Assert
        askedAgain.ShouldBeTrue();
    }

    [Fact]
    public async Task PlayAsync_TheGameIsRunning_SaysSoAndAsksNothing()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.ProcessDetector.IsLotroRunning().Returns(true);

        // Act
        RunResult run = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                return Snapshot(builder, viewModel);
            },
            CancellationToken.None);

        // Assert
        run.Status.ShouldBe("Gra albo jej launcher już działa. Zamknij je i spróbuj ponownie.");
        run.IsPanelVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayAsync_TheCheckItselfFails_StillRuns()
    {
        // Arrange
        ViewModelBuilder builder = ProtectedGame();
        builder.CheckAccessHandler.Handle(Arg.Any<CheckGameFolderAccessQuery>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<GameFolderAccessResponse>>>(_ => throw new InvalidOperationException("a bug"));

        // Act
        RunResult run = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                return Snapshot(builder, viewModel);
            },
            CancellationToken.None);

        // Assert
        run.Status.ShouldBe("Uruchomiono launcher gry.");
        run.CanStartAgain.ShouldBeTrue();
    }

    [Fact]
    public async Task Commands_WithNoQuestion_AreDisabled()
    {
        (bool Folder, bool File, bool NotNow) enabled = await _fixture.Session.Dispatch(
            () =>
            {
                GameFolderAccessViewModel sut = new();
                return (
                    sut.AllowWholeFolderCommand.CanExecute(null),
                    sut.AllowGameFileOnlyCommand.CanExecute(null),
                    sut.NotNowCommand.CanExecute(null));
            },
            CancellationToken.None);

        enabled.ShouldBe((false, false, false));
    }

    public GameFolderAccessTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>
    /// Windows refuses the write for the whole run. The launcher counts as a running game from the moment a run
    /// gets to it, as in the real app after a launch that worked.
    /// </summary>
    private static ViewModelBuilder ProtectedGame(GameFolderAccessResponse? access = null)
    {
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.WriteAccessChecker.CheckFile(ViewModelBuilder.SavedDatFilePath)
            .Returns(new DatFileWriteCheck(DatFileWriteRefusal.AccessDenied));
        builder.LaunchHandler
            .When(handler => handler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()))
            .Do(_ => builder.ProcessDetector.IsLotroRunning().Returns(true));
        builder.CheckAccessHandler.Handle(new CheckGameFolderAccessQuery(ViewModelBuilder.SavedDatFilePath), Arg.Any<CancellationToken>())
            .Returns(Result.Success(access ?? GameFolderAccessResponse.ConsentNeeded(Folder)));
        builder.GrantAccessHandler.Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<GameFolderGrantOutcome>(Error.Failure("Test.WrongCommand", "not the expected command")));
        return builder;
    }

    private static PatchAndPlayViewModel Create(ViewModelBuilder builder)
    {
        builder.Store.Load();
        return builder.PatchAndPlay(builder.GameFolder());
    }

    private Task<RunResult> PlayAndAnswerAsync(ViewModelBuilder builder, GameFolderAccessAnswer answer) =>
        _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await AnswerAsync(viewModel, answer);
                return Snapshot(builder, viewModel);
            },
            CancellationToken.None);

    /// <summary>Through the buttons' commands, so each button is tied to its answer.</summary>
    private static async Task AnswerAsync(PatchAndPlayViewModel viewModel, GameFolderAccessAnswer answer)
    {
        Task play = viewModel.PlayAsync();
        await WaitForTheQuestion(viewModel);
        DelegateCommand button = answer switch
        {
            GameFolderAccessAnswer.WholeFolder => viewModel.Access.AllowWholeFolderCommand,
            GameFolderAccessAnswer.GameFileOnly => viewModel.Access.AllowGameFileOnlyCommand,
            _ => viewModel.Access.NotNowCommand
        };
        button.Execute(null);
        await play;
    }

    private static RunResult Snapshot(ViewModelBuilder builder, PatchAndPlayViewModel viewModel)
    {
        Dispatcher.UIThread.RunJobs();
        return new RunResult(
            viewModel.StatusText,
            builder.Progress.Percent,
            viewModel.Access.IsPanelVisible,
            viewModel.Report.IsVisible,
            viewModel.Report.EventText,
            viewModel.PlayCommand.CanExecute(null));
    }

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

    private sealed record AskingSnapshot(
        string? Question,
        string Status,
        bool CloseRefused,
        bool SessionEndHeld,
        bool GateBusy,
        bool CanPlay,
        bool BarMoving,
        bool SessionEndTouched);

    private sealed record RunResult(
        string Status,
        int Percent,
        bool IsPanelVisible,
        bool IsReportOffered,
        string? ReportText,
        bool CanStartAgain);
}

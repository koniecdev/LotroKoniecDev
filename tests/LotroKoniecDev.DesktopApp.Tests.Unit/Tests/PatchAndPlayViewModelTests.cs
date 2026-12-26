using System.Text.Json.Nodes;
using Avalonia.Threading;
using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// „Graj” over the closed handlers and ports, stubbed (#42, #1668). The progress bar posts to the UI
/// thread, so every test runs on the headless session's thread and runs its jobs before it reads the bar.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class PatchAndPlayViewModelTests
{
    /// <summary>An address the app must ignore when <c>config.json</c> holds one (#1481).</summary>
    private const string Server = "https://tms.staging.example.com/";

    private static readonly string OverrideFile = ViewModelBuilder.Rooted("Pendrive", "polish.txt");

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task PlayAsync_WithASavedGame_RunsTheSettledLaunchOnTheWorkingCopyWithTheBar()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<GameLaunchingResponse>(Error.Failure("Test.WrongCommand", "not the expected paths")));
        builder.LaunchHandler.Handle(
                new GameLaunchingCommand(
                    ViewModelBuilder.SavedDatFilePath,
                    ViewModelBuilder.GameVersionFilePath,
                    ViewModelBuilder.WorkingTranslationFilePath,
                    builder.Progress),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success(new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 10)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: the stub answers only for the working copy under data and the main window's bar.
        run.Status.ShouldBe("Spolszczenie nałożone. Uruchomiono launcher gry.");
        run.Percent.ShouldBe(100);
        run.IsIndeterminate.ShouldBeFalse();
        run.GateBusy.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayAsync_WhileTheLaunchWrites_ShowsThePercentItReports()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        TaskCompletionSource<IProgress<OperationProgress>?> handedOver = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                handedOver.SetResult(call.Arg<GameLaunchingCommand>().Progress);
                return new ValueTask<Result<GameLaunchingResponse>>(launch.Task);
            });

        (bool MovingBefore, int AtStart, bool MovingAtStart, int Later, int AtEnd) bar = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => handedOver.Task.IsCompleted);
                IProgress<OperationProgress> progress = (await handedOver.Task).ShouldNotBeNull();
                Dispatcher.UIThread.RunJobs();
                bool movingBefore = builder.Progress.IsIndeterminate;

                // Act: the patch step reports 0 before its write, then the patcher every 1000 rows.
                progress.Report(new OperationProgress(0, 1));
                Dispatcher.UIThread.RunJobs();
                (int Percent, bool Moving) atStart = (builder.Progress.Percent, builder.Progress.IsIndeterminate);

                progress.Report(new OperationProgress(600, 1000));
                Dispatcher.UIThread.RunJobs();
                int later = builder.Progress.Percent;

                launch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 1000)));
                await run;
                Dispatcher.UIThread.RunJobs();
                return (movingBefore, atStart.Percent, atStart.Moving, later, builder.Progress.Percent);
            },
            CancellationToken.None);

        // Assert
        bar.MovingBefore.ShouldBeTrue();
        bar.AtStart.ShouldBe(0);
        bar.MovingAtStart.ShouldBeFalse();
        bar.Later.ShouldBe(60);
        bar.AtEnd.ShouldBe(100);
    }

    [Fact]
    public async Task PlayAsync_ASecondRun_StartsTheBarAtZeroAgain()
    {
        // Arrange: the first run leaves the bar at 100.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        TaskCompletionSource<Result<GameLaunchingResponse>> secondLaunch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => Interlocked.Increment(ref calls) == 1
                ? new ValueTask<Result<GameLaunchingResponse>>(Result.Success(new GameLaunchingResponse(null, false, 0)))
                : new ValueTask<Result<GameLaunchingResponse>>(secondLaunch.Task));

        (int AfterFirst, int DuringSecond, bool MovingDuringSecond) bar = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                Dispatcher.UIThread.RunJobs();
                int afterFirst = builder.Progress.Percent;

                // Act
                Task second = viewModel.PlayAsync();
                await WaitUntil(() => Volatile.Read(ref calls) == 2);
                Dispatcher.UIThread.RunJobs();
                (int Percent, bool Moving) during = (builder.Progress.Percent, builder.Progress.IsIndeterminate);

                secondLaunch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                await second;
                return (afterFirst, during.Percent, during.Moving);
            },
            CancellationToken.None);

        // Assert: until the write reports, the bar moves with no percent, from 0.
        bar.AfterFirst.ShouldBe(100);
        bar.DuringSecond.ShouldBe(0);
        bar.MovingDuringSecond.ShouldBeTrue();
    }

    [Fact]
    public async Task PlayAsync_WithAnotherServerInTheSettingsFile_DownloadsFromTheBuiltInServerIntoTheDataFolder()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        JsonObject settingsFile = JsonNode.Parse(builder.SettingsFile.Contents!)!.AsObject();
        settingsFile["serverAddress"] = Server;
        builder.SettingsFile.Contents = settingsFile.ToJsonString();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<TranslationFileSyncResponse>(Error.Failure("Test.WrongCommand", "not the expected command")));
        builder.SyncHandler.Handle(
                new SyncTranslationFileCommand(TmsConstants.DefaultBaseUrl, ViewModelBuilder.DownloadedTranslationFilePath),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.Updated, null)));
        builder.Workspace.UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError("wrong source", "not the download")));
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, ViewModelBuilder.GameFiles).Returns(Result.Success());

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Uruchomiono launcher gry.");
    }

    [Fact]
    public async Task PlayAsync_WithAnOverride_UsesThePlayersFileAndNeverDownloads()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameWithTheOverride();
        builder.Workspace.UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError("wrong source", "not the override")));
        builder.Workspace.UseTranslationFile(OverrideFile, ViewModelBuilder.GameFiles).Returns(Result.Success());

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Uruchomiono launcher gry.");
        await builder.SyncHandler.DidNotReceive().Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheOverrideIsGone_NamesTheFileSaysHowToClearItAndNeverFallsBackToTheDownload()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameWithTheOverride();
        builder.Workspace.UseTranslationFile(OverrideFile, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceNotFound(OverrideFile)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            $"Nie znaleziono pliku {OverrideFile}, wybranego w „Ustawieniach”. Podłącz dysk z tym plikiem albo wyczyść pole " +
            "„Własny plik polish.txt” w „Ustawieniach”, a program pobierze spolszczenie z serwera.");
        run.Percent.ShouldBe(0);
        await builder.SyncHandler.DidNotReceive().Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(TranslationFileSyncOutcome.OfflineUsedCache)]
    [InlineData(TranslationFileSyncOutcome.EndpointUnresolvedUsedCache)]
    public async Task PlayAsync_DownloadFailedAndNoEarlierDownload_SaysSoAndLaunchesNothing(TranslationFileSyncOutcome outcome)
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(outcome, "the server could not be reached")));
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceNotFound(ViewModelBuilder.DownloadedTranslationFilePath)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            "Nie udało się pobrać spolszczenia, a na tym komputerze nie ma jeszcze pobranego pliku. " +
            "Sprawdź połączenie z internetem albo spróbuj ponownie później.");
        run.Percent.ShouldBe(0);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheServerSentAFileThatFailedTheCheckAndNoEarlierDownload_SaysSoAndLaunchesNothing()
    {
        // Arrange: the server answered, so the connection advice would send the player the wrong way.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache, "hash mismatch")));
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceNotFound(ViewModelBuilder.DownloadedTranslationFilePath)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            "Serwer przysłał plik spolszczenia, który nie przeszedł sprawdzenia, a na tym komputerze nie ma jeszcze " +
            "pobranego pliku. Spróbuj ponownie później. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheServersFileIsOverTheSizeLimitAndNoEarlierDownload_SaysSoAndLaunchesNothing()
    {
        // Arrange: the connection works, and a retry cannot help, so the text advises neither (#1381).
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.ResponseTooLargeUsedCache, "over the limit")));
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceNotFound(ViewModelBuilder.DownloadedTranslationFilePath)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            "Plik spolszczenia na serwerze jest za duży dla tej wersji programu, a na tym komputerze nie ma jeszcze " +
            "pobranego pliku. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheDownloadCannotBeSaved_SaysTheProgramFolderFailedAndLaunchesNothing()
    {
        // Arrange: a full disk or a locked file in the data folder.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<TranslationFileSyncResponse>(
                DomainErrors.TranslationFileSync.CacheWriteError(ViewModelBuilder.DownloadedTranslationFilePath, "disk full")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Nie udało się przygotować plików spolszczenia w folderze programu. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheOverrideCannotBeRead_NamesTheFileAndLaunchesNothing()
    {
        // Arrange: another program locks the player's file.
        ViewModelBuilder builder = SavedGameWithTheOverride();
        builder.Workspace.UseTranslationFile(OverrideFile, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceUnreadable(OverrideFile, "locked")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(
            $"Nie udało się odczytać pliku {OverrideFile}, wybranego w „Ustawieniach”. Zamknij program, który może go blokować, " +
            "i spróbuj ponownie. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheOverrideCannotBeCopied_SaysTheProgramFolderFailedAndLaunchesNothing()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameWithTheOverride();
        builder.Workspace.UseTranslationFile(OverrideFile, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError(ViewModelBuilder.WorkingTranslationFilePath, "denied")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Nie udało się przygotować plików spolszczenia w folderze programu. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    public static TheoryData<Error> DownloadCopyFailures() =>
    [
        DomainErrors.DesktopPatchWorkspace.FileSystemError(ViewModelBuilder.WorkingTranslationFilePath, "denied"),
        DomainErrors.DesktopPatchWorkspace.SourceUnreadable(ViewModelBuilder.DownloadedTranslationFilePath, "locked")
    ];

    [Theory]
    [MemberData(nameof(DownloadCopyFailures))]
    public async Task PlayAsync_TheDownloadCannotBeCopied_SaysTheProgramFolderFailedAndLaunchesNothing(Error error)
    {
        // Arrange: the download sits in the program's own folder, so either failure is the folder's.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, ViewModelBuilder.GameFiles).Returns(Result.Failure(error));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Nie udało się przygotować plików spolszczenia w folderze programu. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheServerConfirmsADownloadThatIsGone_NamesTheFilesToDelete()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceNotFound(ViewModelBuilder.DownloadedTranslationFilePath)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        string download = ViewModelBuilder.DownloadedTranslationFilePath;
        run.Status.ShouldBe(
            $"Brakuje pobranego pliku spolszczenia {download}. Usuń też plik {download}.etag i spróbuj ponownie, " +
            "a program pobierze spolszczenie od nowa.");
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheDownloadIsGoneRightAfterItWasSaved_SaysTheProgramFolderFailed()
    {
        // Arrange: the server sent a new file, so the connection advice would send the player the wrong way.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.Updated, null)));
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, ViewModelBuilder.GameFiles)
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceNotFound(ViewModelBuilder.DownloadedTranslationFilePath)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Nie udało się przygotować plików spolszczenia w folderze programu. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheSavedGameFile_LaunchesWithThatGameFilesOwnCopyAndVersionFile()
    {
        // Arrange: each game file has its own patch state, so another install's ledger never judges this one.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        DesktopPatchFiles otherGame = new(ViewModelBuilder.Rooted("other", "polish.txt"), ViewModelBuilder.Rooted("other", "version.txt"));
        DesktopPatchFiles savedGame = new(ViewModelBuilder.Rooted("saved", "polish.txt"), ViewModelBuilder.Rooted("saved", "version.txt"));
        builder.Workspace.FilesFor(Arg.Any<string>()).Returns(otherGame);
        builder.Workspace.FilesFor(ViewModelBuilder.SavedDatFilePath).Returns(savedGame);
        builder.Workspace.UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError("wrong game", "not the saved game's copy")));
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, savedGame).Returns(Result.Success());
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<GameLaunchingResponse>(Error.Failure("Test.WrongCommand", "not the saved game's files")));
        builder.LaunchHandler.Handle(
                new GameLaunchingCommand(
                    ViewModelBuilder.SavedDatFilePath, savedGame.GameVersionFilePath, savedGame.WorkingTranslationFilePath, builder.Progress),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success(new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 10)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Spolszczenie nałożone. Uruchomiono launcher gry.");
    }

    [Fact]
    public async Task PlayAsync_TheGameIsRunning_SaysSoBeforeTheDownloadOrTheCopy()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.ProcessDetector.IsLotroRunning().Returns(true);

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Gra albo jej launcher już działa. Zamknij je i spróbuj ponownie.");
        run.Percent.ShouldBe(0);
        run.GateBusy.ShouldBeFalse();
        await builder.SyncHandler.DidNotReceive().Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>());
        builder.Workspace.DidNotReceive().UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public async Task PlayAsync_WhileItGoes_HoldsTheSessionEndWithTheReasonAndReleasesItAtTheEnd()
    {
        // Arrange: the player's own file, because a download ends the hold for its own time (#1381).
        ViewModelBuilder builder = SavedGameWithTheOverride();
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<GameLaunchingResponse>>(launch.Task));

        (bool HeldDuring, bool EndedDuring, bool HeldAfter) hold = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);

                // Act
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.LaunchHandler.ReceivedCalls().Any());
                bool heldDuring = viewModel.HoldSessionEnd();
                bool endedDuring = builder.SessionEndHold.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(ISessionEndHold.End));

                launch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                await run;
                return (heldDuring, endedDuring, viewModel.HoldSessionEnd());
            },
            CancellationToken.None);

        // Assert: Windows' screen needs the reason, and a hold left on would block every later log-off.
        builder.SessionEndHold.Received(1).Begin("Trwa nakładanie spolszczenia");
        hold.HeldDuring.ShouldBeTrue();
        hold.EndedDuring.ShouldBeFalse();
        builder.SessionEndHold.Received(1).End();
        hold.HeldAfter.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayAsync_AFailedRun_StillReleasesTheSessionEndHold()
    {
        // Arrange: the player's own file, so the one release is the end of the run.
        ViewModelBuilder builder = SavedGameWithTheOverride();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<GameLaunchingResponse>>>(_ => throw new InvalidOperationException("a bug"));

        // Act
        await PlayAsync(builder);

        // Assert
        builder.SessionEndHold.Received(1).End();
    }

    [Fact]
    public async Task HoldSessionEnd_WhenNothingRuns_LetsWindowsEndTheSession()
    {
        bool held = await _fixture.Session.Dispatch(
            () =>
            {
                ViewModelBuilder builder = SavedGameUsingTheDownload();
                PatchAndPlayViewModel viewModel = Create(builder);
                builder.Gate.TryEnter();
                return viewModel.HoldSessionEnd();
            },
            CancellationToken.None);

        // An update holds the gate too, but its installer closes the app on purpose.
        held.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayAsync_TheSavedFolderLostItsGameFile_SaysSoAndTouchesNothing()
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(gameFolder: ViewModelBuilder.SavedGameFolder);

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Nie znaleziono pliku gry w wybranym folderze. Sprawdź folder gry w „Ustawieniach”.");
        run.Percent.ShouldBe(0);
        await builder.SyncHandler.DidNotReceive().Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_APortThrows_ShowsTheGeneralTextFreesTheGateAndLaunchesNothing()
    {
        // Arrange: a hand-edited override path with a character no file system accepts throws in the copy.
        ViewModelBuilder builder = SavedGameWithTheOverride();
        builder.Workspace.UseTranslationFile(OverrideFile, ViewModelBuilder.GameFiles).Returns(_ => throw new ArgumentException("Null character in path."));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Coś poszło nie tak. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        run.GateBusy.ShouldBeFalse();
        run.CanStartAgain.ShouldBeTrue();
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_AHandlerThrows_ShowsTheGeneralTextFreesTheGateAndCanRunAgain()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<GameLaunchingResponse>>>(_ => throw new InvalidOperationException("a bug"));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Coś poszło nie tak. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        run.GateBusy.ShouldBeFalse();
        run.CanStartAgain.ShouldBeTrue();
    }

    [Fact]
    public async Task PlayAsync_AHandlerThrows_WritesTheExceptionToTheLog()
    {
        // Arrange: the log is the player's bug report (#41 review note 2).
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        using CapturingLoggerFactory loggerFactory = new();
        builder.PatchAndPlayLogger = new Logger<PatchAndPlayViewModel>(loggerFactory);
        InvalidOperationException bug = new("a bug");
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<GameLaunchingResponse>>>(_ => throw bug);

        // Act
        await PlayAsync(builder);

        // Assert
        loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Error && entry.Exception == bug);
    }

    [Fact]
    public async Task PlayAsync_TheRunsOwnCodeThrowsOutsideItsSteps_ShowsTheGeneralTextFreesTheGateAndLaunchesNothing()
    {
        // Arrange: finding the game's files runs outside the step wrappers (#1672).
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.Workspace.FilesFor(Arg.Any<string>()).Returns(_ => throw new InvalidOperationException("a bug in the workspace"));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Coś poszło nie tak. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
        run.Percent.ShouldBe(0);
        run.GateBusy.ShouldBeFalse();
        run.CanStartAgain.ShouldBeTrue();
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheRunsOwnCodeThrowsOutsideItsSteps_WritesTheExceptionToTheLog()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        using CapturingLoggerFactory loggerFactory = new();
        builder.PatchAndPlayLogger = new Logger<PatchAndPlayViewModel>(loggerFactory);
        InvalidOperationException bug = new("a bug in the workspace");
        builder.Workspace.FilesFor(Arg.Any<string>()).Returns(_ => throw bug);

        // Act
        await PlayAsync(builder);

        // Assert
        loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Error && entry.Exception == bug);
    }

    [Fact]
    public async Task PlayCommand_TheRunFaultsBeforeItsTry_WritesTheExceptionToTheLog()
    {
        // Arrange: the button does not await its run, so only Forget can log the fault (#1672).
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        using CapturingLoggerFactory loggerFactory = new();
        builder.PatchAndPlayLogger = new Logger<PatchAndPlayViewModel>(loggerFactory);
        InvalidOperationException bug = new("a bug in a binding");

        // Act
        await _fixture.Session.Dispatch(
            () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                viewModel.PropertyChanged += (_, _) => throw bug;
                viewModel.PlayCommand.Execute(null);
            },
            CancellationToken.None);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task PlayAsync_WhileAnotherOperationHoldsTheGate_RunsNothingAndKeepsTheButtonDisabled()
    {
        // Arrange: another operation, such as a save of the settings, holds the gate.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.Gate.TryEnter();

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Gotowe.");
        run.CanStartAgain.ShouldBeFalse();
        await builder.SyncHandler.DidNotReceive().Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayCommand_WithNoGameFolderSaved_IsDisabled()
    {
        bool canStart = await _fixture.Session.Dispatch(
            () =>
            {
                ViewModelBuilder builder = new();
                builder.Store.Load();
                PatchAndPlayViewModel viewModel = builder.PatchAndPlay(builder.GameFolder());
                return viewModel.PlayCommand.CanExecute(null);
            },
            CancellationToken.None);

        canStart.ShouldBeFalse();
    }

    [Fact]
    public async Task PlayCommand_WhileTheFirstRunPanelAsks_IsDisabled()
    {
        (bool PanelVisible, bool CanStart) state = await _fixture.Session.Dispatch(
            async () =>
            {
                ViewModelBuilder builder = new();
                builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(gameFolder: ViewModelBuilder.SavedGameFolder);
                GameFolderViewModel gameFolder = builder.GameFolder();
                PatchAndPlayViewModel viewModel = builder.PatchAndPlay(gameFolder);
                await gameFolder.StartAsync();
                return (gameFolder.IsPanelVisible, viewModel.PlayCommand.CanExecute(null));
            },
            CancellationToken.None);

        // The saved folder lost its game file, so the panel asks for another one.
        state.PanelVisible.ShouldBeTrue();
        state.CanStart.ShouldBeFalse();
    }

    public static TheoryData<GameLaunchingResponse, string> LaunchOutcomes() => new()
    {
        { new GameLaunchingResponse(null, false, 0), "Uruchomiono launcher gry." },
        { new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 900), "Spolszczenie nałożone. Uruchomiono launcher gry." },
        {
            new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 0, SkippedCount: 1200),
            "Uruchomiono launcher gry, ale z pliku spolszczenia nie nałożono żadnego tekstu. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu."
        },
        {
            new GameLaunchingResponse(null, false, 0, WipedSubFileCount: 2, RepairFailure: "CannotOpen"),
            "Uruchomiono launcher gry, ale część tekstów będzie po angielsku: nie udało się ponownie nałożyć spolszczenia. " +
            "Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu."
        },
        {
            new GameLaunchingResponse(null, false, 0, IsGameFileDamaged: true),
            "Uruchomiono launcher gry. Plik z tekstami gry jest uszkodzony. Kliknij „Napraw teksty” w „Ustawieniach”, a potem „Graj”."
        },
        {
            new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 900, IsGameFileDamaged: true),
            "Spolszczenie nałożone. Uruchomiono launcher gry. Plik z tekstami gry jest uszkodzony. " +
            "Kliknij „Napraw teksty” w „Ustawieniach”, a potem „Graj”."
        }
    };

    [Theory]
    [MemberData(nameof(LaunchOutcomes))]
    public async Task PlayAsync_EachLaunchOutcome_ShowsItsPolishTextAndEndsTheBarAtHundred(GameLaunchingResponse response, string expectedStatus)
    {
        // Arrange: the patcher moved the bar before the answer.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => ReportThenAnswer(builder, Result.Success(response)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert: the launcher started, so even a run that wrote nothing ends at 100 (#42).
        run.Status.ShouldBe(expectedStatus);
        run.Percent.ShouldBe(100);
        run.IsIndeterminate.ShouldBeFalse();
        run.GateBusy.ShouldBeFalse();
    }

    public static TheoryData<Error, string> LaunchFailures() => new()
    {
        {
            DomainErrors.GameLaunch.LauncherNotFound(ViewModelBuilder.SavedGameFolder),
            "Nie znaleziono pliku LotroLauncher.exe w folderze gry. Sprawdź folder gry w „Ustawieniach”."
        },
        { DomainErrors.GameLaunch.LaunchFailed("The system cannot execute the specified program."), "Nie udało się uruchomić launchera gry. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu." },
        { DomainErrors.GameLaunch.GameAlreadyRunning, "Gra albo jej launcher już działa. Zamknij je i spróbuj ponownie." },
        { DomainErrors.GameLaunch.RepatchFailed("CannotOpen"), "Nie udało się nałożyć spolszczenia. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu." },
        {
            DomainErrors.DesktopPatchWorkspace.FileSystemError("data", "denied"),
            "Nie udało się przygotować plików spolszczenia w folderze programu. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu."
        },
        {
            DomainErrors.GameUpdateCheck.VersionFileError(ViewModelBuilder.GameVersionFilePath, "denied"),
            "Nie udało się przygotować plików spolszczenia w folderze programu. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu."
        },
        { Error.Failure("Test.Unknown", "a code with no text of its own"), "Coś poszło nie tak. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu." }
    };

    [Theory]
    [MemberData(nameof(LaunchFailures))]
    public async Task PlayAsync_ALaunchError_ShowsThePolishTextForItsCodeAndResetsTheBar(Error error, string expectedStatus)
    {
        // Arrange: the failure comes after the patcher moved the bar (a version file that cannot be
        // saved fails after the whole patch), so the 0 at the end is the reset, not the start.
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => ReportThenAnswer(builder, Result.Failure<GameLaunchingResponse>(error)));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe(expectedStatus);
        run.Percent.ShouldBe(0);
        run.IsIndeterminate.ShouldBeFalse();
        run.GateBusy.ShouldBeFalse();
    }

    [Theory]
    [InlineData(TranslationFileSyncOutcome.OfflineUsedCache)]
    [InlineData(TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache)]
    [InlineData(TranslationFileSyncOutcome.ResponseTooLargeUsedCache)]
    [InlineData(TranslationFileSyncOutcome.EndpointUnresolvedUsedCache)]
    public async Task PlayAsync_DownloadFailedButAnEarlierOneExists_LaunchesWithItAndSaysSo(TranslationFileSyncOutcome outcome)
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(outcome, "the server could not be used")));

        // Act
        RunResult run = await PlayAsync(builder);

        // Assert
        run.Status.ShouldBe("Uruchomiono launcher gry. Nie udało się pobrać nowego spolszczenia, więc użyto pobranego wcześniej.");
    }

    [Fact]
    public async Task RefuseClose_DuringARun_RefusesSaysWhyAndHoldsTheGateUntilTheEnd()
    {
        // Arrange
        ViewModelBuilder builder = SavedGameUsingTheDownload();
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<GameLaunchingResponse>>(launch.Task));

        (bool Refused, string Status, bool GateBusy, bool CanStart, bool RefusedAfter) close = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.LaunchHandler.ReceivedCalls().Any());

                // Act
                bool refused = viewModel.RefuseClose();
                (string Status, bool GateBusy, bool CanStart) during =
                    (viewModel.StatusText, builder.Gate.IsBusy, viewModel.PlayCommand.CanExecute(null));

                launch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                await run;
                return (refused, during.Status, during.GateBusy, during.CanStart, viewModel.RefuseClose());
            },
            CancellationToken.None);

        // Assert
        close.Refused.ShouldBeTrue();
        close.Status.ShouldBe("Poczekaj, aż ta operacja się skończy. Potem zamknij okno.");
        close.GateBusy.ShouldBeTrue();
        close.CanStart.ShouldBeFalse();
        close.RefusedAfter.ShouldBeFalse();
    }

    [Fact]
    public async Task RefuseClose_DuringAnUpdate_AllowsTheClose()
    {
        bool refused = await _fixture.Session.Dispatch(
            () =>
            {
                ViewModelBuilder builder = SavedGameUsingTheDownload();
                PatchAndPlayViewModel viewModel = Create(builder);
                builder.Gate.TryEnter();
                return viewModel.RefuseClose();
            },
            CancellationToken.None);

        refused.ShouldBeFalse();
    }

    public PatchAndPlayViewModelTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static ViewModelBuilder SavedGame(string? translationFile = null)
    {
        ViewModelBuilder builder = new();
        builder.Files.AddGame(ViewModelBuilder.SavedGameFolder);
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(
            gameFolder: ViewModelBuilder.SavedGameFolder,
            translationFile: translationFile);
        return builder;
    }

    private static ViewModelBuilder SavedGameUsingTheDownload() => SavedGame();

    private static ViewModelBuilder SavedGameWithTheOverride() => SavedGame(translationFile: OverrideFile);

    private static PatchAndPlayViewModel Create(ViewModelBuilder builder)
    {
        builder.Store.Load();
        return builder.PatchAndPlay(builder.GameFolder());
    }

    /// <summary>The patcher reports every 1000 rows from its own thread; this stands in for one report.</summary>
    private static ValueTask<Result<GameLaunchingResponse>> ReportThenAnswer(
        ViewModelBuilder builder, Result<GameLaunchingResponse> answer)
    {
        builder.Progress.Report(new OperationProgress(600, 1000));
        return new ValueTask<Result<GameLaunchingResponse>>(answer);
    }

    private Task<RunResult> PlayAsync(ViewModelBuilder builder) =>
        _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                Dispatcher.UIThread.RunJobs();
                return new RunResult(
                    viewModel.StatusText,
                    builder.Progress.Percent,
                    builder.Progress.IsIndeterminate,
                    builder.Gate.IsBusy,
                    viewModel.PlayCommand.CanExecute(null));
            },
            CancellationToken.None);

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
            Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed record RunResult(string Status, int Percent, bool IsIndeterminate, bool GateBusy, bool CanStartAgain);
}

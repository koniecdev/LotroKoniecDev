using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// Which errors offer a report, with which step and code, in „Graj”, the first run and the settings window
/// (spec 0020, "Steps and codes"). The update line is covered with the start window.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class ErrorReportPlacesTests
{
    private static readonly string OverrideFile = ViewModelBuilder.Rooted("Pendrive", "polish.txt");

    private readonly HeadlessSessionFixture _fixture;

    /// <summary>The errors of the launch step, and whether the player can fix the cause without us.</summary>
    public static TheoryData<Error, bool> LaunchErrors() => new()
    {
        { DomainErrors.GameLaunch.LaunchFailed("not a program"), true },
        { DomainErrors.GameLaunch.RepatchFailed("CannotOpen"), true },
        { DomainErrors.DesktopPatchWorkspace.FileSystemError("data", "denied"), true },
        { Error.Failure("Test.Unknown", "a code with no text of its own"), true },
        { DomainErrors.GameLaunch.GameAlreadyRunning, false },
        { DomainErrors.GameLaunch.LauncherNotFound(ViewModelBuilder.SavedGameFolder), false }
    };

    public static TheoryData<GameLaunchingResponse> LaunchesThatWorked() => new()
    {
        new GameLaunchingResponse(null, false, 0),
        new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 900),
        new GameLaunchingResponse(null, false, 0, IsGameFileDamaged: true)
    };

    /// <summary>The launcher started and the translation did not work, with what the report must say about it.</summary>
    public static TheoryData<GameLaunchingResponse, string, string> LaunchesWithNoTranslation() => new()
    {
        {
            new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 0, SkippedCount: 1200),
            "PatchAndPlay.NothingApplied",
            "1200 skipped"
        },
        {
            new GameLaunchingResponse(null, false, 0, WipedSubFileCount: 2, RepairFailure: "CannotOpen"),
            "PatchAndPlay.RepairFailed",
            "CannotOpen"
        }
    };

    [Theory]
    [MemberData(nameof(LaunchErrors))]
    public async Task PlayAsync_AFailedLaunch_OffersAReportUnlessThePlayerCanFixIt(Error error, bool isOffered)
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<GameLaunchingResponse>(error));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(isOffered ? ("launch", error.Code) : null);
        viewModel.Report.EventText.Contains(error.Message, StringComparison.Ordinal).ShouldBe(isOffered);
    }

    [Theory]
    [MemberData(nameof(LaunchesThatWorked))]
    public async Task PlayAsync_ALaunchThatWorked_OffersNoReport(GameLaunchingResponse response)
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success(response));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        viewModel.Report.IsVisible.ShouldBeFalse();
    }

    [Theory]
    [MemberData(nameof(LaunchesWithNoTranslation))]
    public async Task PlayAsync_ALaunchWithNoTranslation_ReportsWhatHappened(GameLaunchingResponse response, string code, string message)
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success(response));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("launch", code));
        viewModel.Report.EventText.ShouldContain(message);
    }

    [Fact]
    public async Task PlayAsync_AStepThatThrows_ReportsTheExceptionAndTheStep()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<GameLaunchingResponse>>>(_ => throw new InvalidOperationException("a bug in the launch"));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("launch", "PatchAndPlay.Unexpected"));
        viewModel.Report.EventText.ShouldContain("System.InvalidOperationException");
        viewModel.Report.EventText.ShouldContain("a bug in the launch");
    }

    [Theory]
    [InlineData(true, "copy the player's translation file")]
    [InlineData(false, "copy the downloaded translation file")]
    public async Task PlayAsync_ACopyThatThrows_ReportsTheExceptionAndTheStep(bool isThePlayersFile, string step)
    {
        // Arrange: a path edited by hand can hold a character no file system takes, and the copy then throws.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        if (isThePlayersFile)
        {
            builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(ViewModelBuilder.SavedGameFolder, OverrideFile);
        }

        builder.Workspace.UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>())
            .Returns(_ => throw new ArgumentException("Null character in path."));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe((step, "PatchAndPlay.Unexpected"));
        viewModel.Report.EventText.ShouldContain("System.ArgumentException");
        viewModel.Report.EventText.ShouldContain("Null character in path.");
    }

    [Fact]
    public async Task PlayAsync_TheCheckForARunningGameThrows_ReportsTheExceptionAndTheStep()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.ProcessDetector.IsLotroRunning().Returns(_ => throw new InvalidOperationException("a bug in the check"));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("check that the game is not running", "PatchAndPlay.Unexpected"));
        viewModel.Report.EventText.ShouldContain("a bug in the check");
    }

    [Fact]
    public async Task PlayAsync_ASecondRunThatFailsElsewhere_ReportsItsOwnStep()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<GameLaunchingResponse>(DomainErrors.GameLaunch.LaunchFailed("not a program")));

        // Act
        (string Step, string Code)? offered = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                builder.Workspace.UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>())
                    .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError("data", "denied")));
                await viewModel.PlayAsync();
                return Offered(viewModel.Report);
            },
            CancellationToken.None);

        // Assert
        offered.ShouldBe(("copy the downloaded translation file", DomainErrors.DesktopPatchWorkspace.FileSystemErrorCode));
    }

    [Fact]
    public async Task PlayAsync_TheRunsOwnCodeThrows_ReportsTheException()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.Workspace.FilesFor(Arg.Any<string>()).Returns(_ => throw new InvalidOperationException("a bug in the workspace"));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("run", "PatchAndPlay.Unexpected"));
        viewModel.Report.EventText.ShouldContain("a bug in the workspace");
    }

    [Fact]
    public async Task PlayAsync_TheDownloadCannotBeSaved_ReportsTheStepAndTheCode()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure<TranslationFileSyncResponse>(DomainErrors.TranslationFileSync.CacheWriteError("data", "disk full")));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("download the translation file", DomainErrors.TranslationFileSync.CacheWriteErrorCode));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayAsync_AgainWhileItsReportIsOnItsWay_StillShowsThePlayerTheNumber(bool secondRunFails)
    {
        // Arrange: send, then retry, is the natural order of clicks. Sentry answers in the middle of the second run.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        TaskCompletionSource<Result<GameLaunchingResponse>> secondRun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Result<GameLaunchingResponse> failure = Result.Failure<GameLaunchingResponse>(DomainErrors.GameLaunch.LaunchFailed("not a program"));
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<GameLaunchingResponse>>(failure), _ => new ValueTask<Result<GameLaunchingResponse>>(secondRun.Task));

        // Act
        (string? Sent, bool OffersANewReport) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                Task send = viewModel.Report.SendAsync();
                Task run = viewModel.PlayAsync();
                answer.SetResult(Result.Success());
                await send;
                secondRun.SetResult(secondRunFails ? failure : Result.Success(new GameLaunchingResponse(null, false, 0)));
                await run;
                return (viewModel.Report.SentText, viewModel.Report.IsChoiceVisible);
            },
            CancellationToken.None);

        // Assert
        shown.Sent.ShouldNotBeNull().ShouldContain(builder.SentReports.ShouldHaveSingleItem().ReportNumber);
        shown.OffersANewReport.ShouldBe(secondRunFails);
    }

    [Fact]
    public async Task PlayAsync_TheServersFileWasRefused_ReportsWhyItWas()
    {
        // Arrange: the sync itself ends well, so the failed copy after it must not name the reason.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache, "hash mismatch")));
        NoDownloadOnDisk(builder);

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("download the translation file", "PatchAndPlay.DownloadRefused"));
        viewModel.Report.EventText.ShouldContain("hash mismatch");
    }

    [Fact]
    public async Task PlayAsync_TheServersFileIsOverTheSizeLimit_ReportsTheLimit()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.ResponseTooLargeUsedCache, "limit 1234")));
        NoDownloadOnDisk(builder);

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("download the translation file", "PatchAndPlay.DownloadTooLarge"));
        viewModel.Report.EventText.ShouldContain("limit 1234");
    }

    [Theory]
    [InlineData(TranslationFileSyncOutcome.Updated, true)]
    [InlineData(TranslationFileSyncOutcome.UpToDate, false)]
    [InlineData(TranslationFileSyncOutcome.OfflineUsedCache, false)]
    public async Task PlayAsync_NoDownloadOnDisk_OffersAReportOnlyWhenTheAppJustSavedIt(TranslationFileSyncOutcome outcome, bool isOffered)
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(outcome, null)));
        NoDownloadOnDisk(builder);

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(isOffered
            ? ("copy the downloaded translation file", DomainErrors.DesktopPatchWorkspace.SourceNotFoundCode)
            : null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PlayAsync_ThePlayersOwnFile_OffersAReportWhenItCannotBeReadAndNotWhenItIsMissing(bool exists)
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(ViewModelBuilder.SavedGameFolder, OverrideFile);
        builder.Workspace.UseTranslationFile(OverrideFile, ViewModelBuilder.GameFiles).Returns(Result.Failure(exists
            ? DomainErrors.DesktopPatchWorkspace.SourceUnreadable(OverrideFile, "locked")
            : DomainErrors.DesktopPatchWorkspace.SourceNotFound(OverrideFile)));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(exists
            ? ("copy the player's translation file", DomainErrors.DesktopPatchWorkspace.SourceUnreadableCode)
            : null);
    }

    [Fact]
    public async Task PlayAsync_ASecondRunThatWorks_TakesTheOldReportAway()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>()).Returns(
            Result.Failure<GameLaunchingResponse>(DomainErrors.GameLaunch.LaunchFailed("not a program")),
            Result.Success(new GameLaunchingResponse(null, false, 0)));

        // Act
        (bool AfterFailure, bool AfterSuccess) visible = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                bool afterFailure = viewModel.Report.IsVisible;
                await viewModel.PlayAsync();
                return (afterFailure, viewModel.Report.IsVisible);
            },
            CancellationToken.None);

        // Assert
        visible.ShouldBe((true, false));
    }

    [Fact]
    public async Task ChooseFolderAsync_ThePickerThrows_OffersAReportUntilTheNextStatus()
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.Picker.PickGameFolderAsync().Returns(Task.FromException<string?>(new InvalidOperationException("no window")));
        GameFolderViewModel viewModel = builder.GameFolder();
        await viewModel.StartAsync();

        // Act
        await viewModel.ChooseFolderAsync();
        (string Step, string Code)? offered = Offered(viewModel.Report);
        string text = viewModel.Report.EventText;
        builder.Files.AddGame(ViewModelBuilder.SavedGameFolder);
        builder.Picker.PickGameFolderAsync().Returns(ViewModelBuilder.SavedGameFolder);
        await viewModel.ChooseFolderAsync();

        // Assert
        offered.ShouldBe(("choose the game folder", "GameFolder.ChooseFailed"));
        text.ShouldContain("no window");
        viewModel.Report.IsVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task ChooseFolderAsync_TheSettingsCannotBeSaved_OffersAReport()
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.Files.AddGame(ViewModelBuilder.SavedGameFolder);
        builder.SettingsFile.WriteFailure = new IOException("disk full");
        GameFolderViewModel viewModel = builder.PickingFolder(ViewModelBuilder.SavedGameFolder).GameFolder();
        await viewModel.StartAsync();

        // Act
        await viewModel.ChooseFolderAsync();

        // Assert
        Offered(viewModel.Report).ShouldBe(("save the settings", "Settings.SaveFailed"));
        viewModel.Report.EventText.ShouldContain("disk full");
    }

    [Fact]
    public void SettingsSave_TheFileCannotBeWritten_OffersAReportUntilTheWindowOpensAgain()
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.Files.AddGame(ViewModelBuilder.SavedGameFolder);
        builder.SettingsFile.WriteFailure = new UnauthorizedAccessException("denied");
        SettingsViewModel viewModel = builder.Settings();
        viewModel.GameFolder = ViewModelBuilder.SavedGameFolder;

        // Act
        viewModel.Save();
        (string Step, string Code)? offered = Offered(viewModel.Report);
        viewModel.BeginEdit();

        // Assert
        offered.ShouldBe(("save the settings", "Settings.SaveFailed"));
        viewModel.Report.IsVisible.ShouldBeFalse();
    }

    [Fact]
    public void SettingsSave_AFolderWithNoGame_OffersNoReportBecauseThePlayerCanFixIt()
    {
        // Arrange
        SettingsViewModel viewModel = new ViewModelBuilder().Settings();
        viewModel.GameFolder = ViewModelBuilder.SavedGameFolder;

        // Act
        viewModel.Save();

        // Assert
        viewModel.IsErrorVisible.ShouldBeTrue();
        viewModel.Report.IsVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task SettingsBrowse_ThePickerThrows_OffersAReport()
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.Picker.PickTranslationFileAsync().Returns(Task.FromException<string?>(new InvalidOperationException("no window")));
        SettingsViewModel viewModel = builder.Settings();

        // Act
        await viewModel.BrowseTranslationFileAsync();

        // Assert
        Offered(viewModel.Report).ShouldBe(("choose a path in the settings", "Settings.PickerFailed"));
        viewModel.Report.EventText.ShouldContain("no window");
    }

    [Fact]
    public void StoreSave_AWriteThatWorksAfterOneThatFailed_ForgetsTheFailure()
    {
        // Arrange
        ViewModelBuilder builder = new();
        builder.SettingsFile.WriteFailure = new IOException("disk full");
        builder.Store.Save(DesktopSettings.Default);
        ErrorReportFailure? afterFailure = builder.Store.LastSaveFailure;

        // Act
        builder.SettingsFile.WriteFailure = null;
        builder.Store.Save(DesktopSettings.Default);

        // Assert
        afterFailure.ShouldNotBeNull().Message.ShouldBe("disk full");
        builder.Store.LastSaveFailure.ShouldBeNull();
    }

    [Fact]
    public async Task PlayAsync_TheDownloadEndsWithACancelNobodyAskedFor_ReportsTheDownloadStep()
    {
        // Arrange: only a close may cancel the download, so any other cancel is a bug of that step (#1381).
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<TranslationFileSyncResponse>>>(_ => throw new OperationCanceledException("a bug"));

        // Act
        PatchAndPlayViewModel viewModel = await PlayAsync(builder);

        // Assert
        Offered(viewModel.Report).ShouldBe(("download the translation file", "PatchAndPlay.Unexpected"));
    }

    public ErrorReportPlacesTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static PatchAndPlayViewModel Create(ViewModelBuilder builder)
    {
        builder.Store.Load();
        return builder.PatchAndPlay(builder.GameFolder());
    }

    private static void NoDownloadOnDisk(ViewModelBuilder builder) =>
        builder.Workspace.UseTranslationFile(ViewModelBuilder.DownloadedTranslationFilePath, Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.DesktopPatchWorkspace.SourceNotFound(ViewModelBuilder.DownloadedTranslationFilePath)));

    /// <summary>Read from the text that goes out, as Sentry would group it.</summary>
    private static (string Step, string Code)? Offered(ErrorReportViewModel report)
    {
        if (!report.IsVisible)
        {
            return null;
        }

        JsonElement tags = JsonDocument.Parse(report.EventText).RootElement.GetProperty("tags");
        return (tags.GetProperty("step").GetString()!, tags.GetProperty("code").GetString()!);
    }

    private Task<PatchAndPlayViewModel> PlayAsync(ViewModelBuilder builder) =>
        _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                return viewModel;
            },
            CancellationToken.None);
}

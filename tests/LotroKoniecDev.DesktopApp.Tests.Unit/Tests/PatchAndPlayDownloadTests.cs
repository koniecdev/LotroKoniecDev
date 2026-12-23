using Avalonia.Threading;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The download step of „Graj”: how long it may go unexplained, and what a close does to it (owner decision of
/// 2026-12-23 on #1381). Every other step still refuses a close.
/// </summary>
[Collection(HeadlessSessionCollection.Name)]
public sealed class PatchAndPlayDownloadTests
{
    private const string NormalLine = "Sprawdzam spolszczenie i uruchamiam grę…";
    private const string WaitingLine = "Czekam na plik spolszczenia z serwera. Na wolnym łączu może to trochę potrwać.";
    private const string CloseRefusedLine = "Poczekaj, aż ta operacja się skończy. Potem zamknij okno.";

    private static readonly string OverrideFile = ViewModelBuilder.Rooted("Pendrive", "polish.txt");

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task PlayAsync_ARunThatDownloads_HoldsTheSessionEndBeforeAndAfterTheDownloadOnly()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<CleanStartSettlement>> settle = HoldTheSettle(builder);
        TaskCompletionSource<Result<TranslationFileSyncResponse>> download = HoldTheDownload(builder);
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = HoldTheLaunch(builder);

        // Act
        (bool Before, bool During, bool After) held = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.SettleHandler.ReceivedCalls().Any());
                bool before = viewModel.HoldSessionEnd();
                settle.SetResult(Result.Success(CleanStartSettlement.NothingSetAside));

                await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());
                bool during = viewModel.HoldSessionEnd();
                download.SetResult(Downloaded());

                await WaitUntil(() => builder.LaunchHandler.ReceivedCalls().Any());
                bool after = viewModel.HoldSessionEnd();
                launch.SetResult(Launched());
                await run;
                return (before, during, after);
            },
            CancellationToken.None);

        // Assert
        held.ShouldBe((true, false, true));
        builder.SessionEndHold.ReceivedCalls().Select(call => call.GetMethodInfo().Name).ShouldBe(
            [nameof(ISessionEndHold.Begin), nameof(ISessionEndHold.End), nameof(ISessionEndHold.Begin), nameof(ISessionEndHold.End)]);
    }

    /// <param name="answer">What the sync answers after the close, or <c>null</c> when the cancel leaves it as an exception.</param>
    [Theory]
    [InlineData(null)]
    [InlineData(TranslationFileSyncOutcome.OfflineUsedCache)]
    [InlineData(TranslationFileSyncOutcome.Updated)]
    public async Task RefuseClose_DuringTheDownload_LetsTheWindowCloseAndNothingMoreHappens(TranslationFileSyncOutcome? answer)
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.PatchAndPlayLogger = new Logger<PatchAndPlayViewModel>(loggerFactory);
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<Result<TranslationFileSyncResponse>>(
                AnswerAfterTheCancelAsync(answer, call.Arg<CancellationToken>())));

        // Act
        (bool Refused, bool Held, bool OffersReport) close = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());
                bool refused = viewModel.RefuseClose();
                bool held = viewModel.HoldSessionEnd();
                await run;
                return (refused, held, viewModel.Report.IsVisible);
            },
            CancellationToken.None);

        // Assert
        close.ShouldBe((false, false, false));
        builder.SessionEndHold.ReceivedCalls().Select(call => call.GetMethodInfo().Name).ShouldBe(
            [nameof(ISessionEndHold.Begin), nameof(ISessionEndHold.End), nameof(ISessionEndHold.End)],
            "a stopped run must not hold a shutdown again");
        builder.Workspace.DidNotReceive().UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>());
        builder.CleanStartFiles.DidNotReceive().ForgetCleanGameFile(Arg.Any<DesktopPatchFiles>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
        CapturingLoggerFactory.LogEntry line = loggerFactory.Entries.ShouldHaveSingleItem();
        line.Level.ShouldBe(LogLevel.Information);
        line.Message.ShouldBe("The window closed during the download, so the app stops it and ends");
    }

    [Fact]
    public async Task PlayAsync_TheDownloadEndsWithACancelNobodyAskedFor_IsAFailureLikeAnyOther()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<TranslationFileSyncResponse>>>(_ => throw new OperationCanceledException("a bug"));

        // Act
        string status = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                await viewModel.PlayAsync();
                return viewModel.StatusText;
            },
            CancellationToken.None);

        // Assert
        status.ShouldBe("Coś poszło nie tak. Szczegóły są w pliku data\\LotroPoPolsku.log w folderze programu.");
    }

    [Fact]
    public async Task PlayAsync_TheGameStartsDuringTheDownload_EndsTheRunAndKeepsTheMarkOfACleanGameFile()
    {
        // Arrange: without the mark, a later switch-off would download the whole 2 GB game file again (spec 0022).
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<TranslationFileSyncResponse>> download = HoldTheDownload(builder);

        // Act
        string status = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());
                builder.ProcessDetector.IsLotroRunning().Returns(true);
                download.SetResult(Downloaded());
                await run;
                return viewModel.StatusText;
            },
            CancellationToken.None);

        // Assert
        status.ShouldBe("Gra albo jej launcher już działa. Zamknij je i spróbuj ponownie.");
        builder.CleanStartFiles.DidNotReceive().ForgetCleanGameFile(Arg.Any<DesktopPatchFiles>());
        await builder.LaunchHandler.DidNotReceive().Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PlayAsync_TheGameStartsDuringTheDownloadAfterACleanStartThatFailed_StillSaysThatItFailed()
    {
        // Arrange: this run put the old game file back, and no later run says so again.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(CleanStartSettlement.PutBack));
        TaskCompletionSource<Result<TranslationFileSyncResponse>> download = HoldTheDownload(builder);

        // Act
        string status = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());
                builder.ProcessDetector.IsLotroRunning().Returns(true);
                download.SetResult(Downloaded());
                await run;
                return viewModel.StatusText;
            },
            CancellationToken.None);

        // Assert
        status.ShouldBe($"{PatchAndPlayTexts.GameRunning} {PatchAndPlayTexts.CleanStartFailed(willRetry: false)}");
    }

    [Fact]
    public async Task PlayAsync_ADownloadThatTakesFiveSeconds_SaysWhatItWaitsForUntilTheDownloadEnds()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<TranslationFileSyncResponse>> download = HoldTheDownload(builder);
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = HoldTheLaunch(builder);

        // Act
        (string JustBefore, string AtFiveSeconds, string AfterTheDownload) status = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());

                builder.Clock.Advance(TimeSpan.FromMilliseconds(4999));
                Dispatcher.UIThread.RunJobs();
                string justBefore = viewModel.StatusText;

                builder.Clock.Advance(TimeSpan.FromMilliseconds(1));
                await WaitUntil(() => viewModel.StatusText != justBefore);
                string atFiveSeconds = viewModel.StatusText;

                download.SetResult(Downloaded());
                await WaitUntil(() => builder.LaunchHandler.ReceivedCalls().Any());
                string afterTheDownload = viewModel.StatusText;
                launch.SetResult(Launched());
                await run;
                return (justBefore, atFiveSeconds, afterTheDownload);
            },
            CancellationToken.None);

        // Assert
        status.ShouldBe((NormalLine, WaitingLine, NormalLine));
    }

    [Fact]
    public async Task RefuseClose_RefusedBeforeTheDownload_ItsTextGoesWhenTheDownloadStarts()
    {
        // Arrange: from the download on, a close works, so "wait until it ends" would be false.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<CleanStartSettlement>> settle = HoldTheSettle(builder);
        TaskCompletionSource<Result<TranslationFileSyncResponse>> download = HoldTheDownload(builder);

        // Act
        (bool Refused, string AfterTheRefusal, string DuringTheDownload) close = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.SettleHandler.ReceivedCalls().Any());
                bool refused = viewModel.RefuseClose();
                string afterTheRefusal = viewModel.StatusText;

                settle.SetResult(Result.Success(CleanStartSettlement.NothingSetAside));
                await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());
                string duringTheDownload = viewModel.StatusText;
                download.SetResult(Downloaded());
                await run;
                return (refused, afterTheRefusal, duringTheDownload);
            },
            CancellationToken.None);

        // Assert
        close.ShouldBe((true, CloseRefusedLine, NormalLine));
    }

    [Fact]
    public async Task RefuseClose_DuringTheCopyOfThePlayersOwnFile_IsRefused()
    {
        // Arrange: that run downloads nothing, so no part of it lets a close pass.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(ViewModelBuilder.SavedGameFolder, OverrideFile);
        using ManualResetEventSlim copy = new();
        builder.Workspace.UseTranslationFile(OverrideFile, Arg.Any<DesktopPatchFiles>())
            .Returns(_ =>
            {
                copy.Wait(TimeSpan.FromSeconds(30));
                return Result.Success();
            });

        // Act
        bool refused = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.Workspace.ReceivedCalls()
                    .Any(call => call.GetMethodInfo().Name == nameof(IDesktopPatchWorkspace.UseTranslationFile)));
                bool refusedDuring = viewModel.RefuseClose();
                copy.Set();
                await run;
                return refusedDuring;
            },
            CancellationToken.None);

        // Assert
        refused.ShouldBeTrue();
    }

    [Fact]
    public async Task RefuseClose_DuringTheDownload_TheRunEndsWithNoFailureText()
    {
        // Arrange: the player stopped the download by closing the window, so nothing failed.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame().DownloadingUntilCancelled();

        // Act
        string status = await _fixture.Session.Dispatch(
            async () =>
            {
                PatchAndPlayViewModel viewModel = Create(builder);
                Task run = viewModel.PlayAsync();
                await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());
                viewModel.RefuseClose();
                await run;
                return viewModel.StatusText;
            },
            CancellationToken.None);

        // Assert
        status.ShouldBe(NormalLine);
    }

    public PatchAndPlayDownloadTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static PatchAndPlayViewModel Create(ViewModelBuilder builder)
    {
        builder.Store.Load();
        return builder.PatchAndPlay(builder.GameFolder());
    }

    private static TaskCompletionSource<Result<CleanStartSettlement>> HoldTheSettle(ViewModelBuilder builder)
    {
        TaskCompletionSource<Result<CleanStartSettlement>> settle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<CleanStartSettlement>>(settle.Task));
        return settle;
    }

    private static TaskCompletionSource<Result<TranslationFileSyncResponse>> HoldTheDownload(ViewModelBuilder builder)
    {
        TaskCompletionSource<Result<TranslationFileSyncResponse>> download = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<TranslationFileSyncResponse>>(download.Task));
        return download;
    }

    private static TaskCompletionSource<Result<GameLaunchingResponse>> HoldTheLaunch(ViewModelBuilder builder)
    {
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<GameLaunchingResponse>>(launch.Task));
        return launch;
    }

    private static Result<TranslationFileSyncResponse> Downloaded() =>
        Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.Updated, null));

    private static Result<GameLaunchingResponse> Launched() =>
        Result.Success(new GameLaunchingResponse(null, false, 0));

    private static async Task<Result<TranslationFileSyncResponse>> AnswerAfterTheCancelAsync(
        TranslationFileSyncOutcome? answer, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        }
        catch (OperationCanceledException) when (answer is not null)
        {
        }

        return Result.Success(new TranslationFileSyncResponse(answer ?? TranslationFileSyncOutcome.Updated, null));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
            Dispatcher.UIThread.RunJobs();
        }
    }
}

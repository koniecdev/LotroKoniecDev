using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Presentation.Views;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The start of the app (spec 0016): the start window runs the update before anything of the main
/// window is built, and hands over to it only when there is nothing to install or the update failed
/// (owner decision of 2026-12-08 on #1679).
/// </summary>
/// <remarks>
/// The lifetime is a substitute, which shows no window on its own, so each test shows the start window
/// as the lifetime would. Every window closes in a <c>finally</c>: the session is shared.
/// </remarks>
[Collection(HeadlessSessionCollection.Name)]
public sealed class AppStartTests
{
    private static readonly AvailableAppUpdate Update = new(
        new DesktopVersion(0, 3, 0),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256"));

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task Wire_BeforeTheMinimumTimeEnds_KeepsTheStartWindowAsTheOnlyWindow()
    {
        int mainWindowsBuilt = 0;
        FakeServiceProvider services = Services(
            ViewModelBuilder.DevelopmentBuildCheck(),
            () =>
            {
                mainWindowsBuilt++;
                return ViewModelBuilder.WithASavedGame().MainWindow();
            });

        (bool StartWindowIsMain, string? Title) state = await _fixture.Session.Dispatch(
            async () =>
            {
                // Arrange
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();

                // Act
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.FromHours(1));
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    // Awaiting lets the dispatcher run, so a hand-over that ignored the minimum would happen here.
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    return (desktop.MainWindow is StartWindow, desktop.MainWindow?.Title);
                }
                finally
                {
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.StartWindowIsMain.ShouldBeTrue();
        state.Title.ShouldBe("LOTRO po Polsku – aktualizacja");
        mainWindowsBuilt.ShouldBe(0);
    }

    [Fact]
    public async Task Wire_NothingToInstall_OpensTheMainWindowBeforeClosingTheStartWindow()
    {
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        FakeServiceProvider services = Services(ViewModelBuilder.DevelopmentBuildCheck(), () => viewModel);

        (object? MainWindowDataContext, bool MainWindowOpenWhenStartClosed, bool StartOpen) state = await _fixture.Session.Dispatch(
            async () =>
            {
                // Arrange
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldBeOfType<StartWindow>();
                start.Show();
                bool mainWindowOpenWhenStartClosed = false;
                start.Closed += (_, _) => mainWindowOpenWhenStartClosed = desktop.MainWindow is MainWindow { IsVisible: true };

                try
                {
                    // Act
                    await WaitUntil(() => !start.IsVisible);
                    return (desktop.MainWindow?.DataContext, mainWindowOpenWhenStartClosed, start.IsVisible);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: with the default shutdown mode, closing the last open window would end the app.
        state.MainWindowDataContext.ShouldBeSameAs(viewModel);
        state.MainWindowOpenWhenStartClosed.ShouldBeTrue();
        state.StartOpen.ShouldBeFalse();
        viewModel.IsUpdateStatusVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task Wire_AFailedCheck_OpensTheMainWindowWithTheReasonAndGrajWorks()
    {
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        FakeServiceProvider services = Services(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.CheckFailed(DomainErrors.AppUpdate.RateLimited(403))),
            () => viewModel);

        (string? Reason, bool PlayEnabled) state = await _fixture.Session.Dispatch(
            async () =>
            {
                // Arrange
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    // Act
                    await WaitUntil(() => desktop.MainWindow is MainWindow && viewModel.PatchAndPlay.PlayCommand.CanExecute(null));
                    return (
                        desktop.MainWindow.ShouldBeOfType<MainWindow>().FindControl<TextBlock>("UpdateStatusText")?.Text,
                        viewModel.PatchAndPlay.PlayCommand.CanExecute(null));
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.Reason.ShouldBe(
            "Nie udało się sprawdzić aktualizacji: GitHub chwilowo ogranicza liczbę zapytań, spróbuj później. Program działa dalej w wersji 0.2.0.");
        state.PlayEnabled.ShouldBeTrue();
    }

    [Fact]
    public async Task Wire_AnUpdate_RunsTheInstallWithoutBuildingAnythingOfTheMainWindow()
    {
        // Arrange: the emergency path (owner decision of 2026-12-08 on #1679). The main window's code is
        // broken, and the update must still run: a fixed release can then repair it.
        int mainWindowsBuilt = 0;
        TaskCompletionSource<Result> installerEnds = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ICommandHandler<InstallAppUpdateCommand, Result> install = ViewModelBuilder.InstallAnsweringWhen(
            installerEnds.Task, AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller, AppUpdateStage.WaitingForInstaller);
        FakeServiceProvider services = Services(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            () =>
            {
                mainWindowsBuilt++;
                throw new InvalidOperationException("The main window's code is broken.");
            },
            install);
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();

        bool installStartedBeforeAnyMainWindow = await _fixture.Session.Dispatch(
            async () =>
            {
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    // Act
                    await WaitUntil(() => install.ReceivedCalls().Any());
                    bool started = mainWindowsBuilt == 0;

                    // The installer ends with success while the app still runs, so the app ends.
                    installerEnds.SetResult(Result.Success());
                    await WaitUntil(() => desktop.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(desktop.Shutdown)));
                    return started;
                }
                finally
                {
                    installerEnds.TrySetResult(Result.Success());
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        installStartedBeforeAnyMainWindow.ShouldBeTrue();
        mainWindowsBuilt.ShouldBe(0);
        desktop.Received(1).Shutdown(0);
    }

    [Fact]
    public async Task Wire_TheStartWindowClosedWhileTheInstallerRuns_NeverOpensTheMainWindow()
    {
        // Arrange: a close the start window lets through ends the app; it must never skip the update.
        int mainWindowsBuilt = 0;
        TaskCompletionSource<Result> installerEnds = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ICommandHandler<InstallAppUpdateCommand, Result> install = ViewModelBuilder.InstallAnsweringWhen(
            installerEnds.Task, AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller, AppUpdateStage.WaitingForInstaller);
        FakeServiceProvider services = Services(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            () =>
            {
                mainWindowsBuilt++;
                return ViewModelBuilder.WithASavedGame().MainWindow();
            },
            install);
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();

        bool startClosed = await _fixture.Session.Dispatch(
            async () =>
            {
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.DataContext is StartWindowViewModel { Phase: StartPhase.WaitingForInstaller });

                    // Act
                    start.Close();
                    installerEnds.SetResult(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(5)));
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    return !start.IsVisible;
                }
                finally
                {
                    installerEnds.TrySetResult(Result.Success());
                    if (desktop.MainWindow is MainWindow opened)
                    {
                        opened.Close();
                    }

                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        startClosed.ShouldBeTrue();
        mainWindowsBuilt.ShouldBe(0);
    }

    [Fact]
    public async Task Wire_AStartViewModelThatCannotBeBuilt_OpensTheMainWindowWithTheReason()
    {
        // Arrange: the start window's own code is broken, so the update cannot run, but „Graj” must.
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        FakeServiceProvider services = new FakeServiceProvider()
            .Add<StartWindowViewModel>(() => throw new InvalidOperationException("The start window's code is broken."))
            .Add(() => new InstalledAppVersion("0.2.0"))
            .Add(() => viewModel);

        bool handedOver = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();

                // Act
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    return desktop.MainWindow is MainWindow;
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        handedOver.ShouldBeTrue();
        viewModel.UpdateStatusText.ShouldBe("Nie udało się sprawdzić aktualizacji: nieoczekiwany błąd. Program działa dalej w wersji 0.2.0.");
    }

    [Fact]
    public async Task Wire_AStartViewModelThatCannotBeBuiltWithNoKnownVersion_ShowsADashForTheVersion()
    {
        // Arrange
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        FakeServiceProvider services = new FakeServiceProvider()
            .Add<StartWindowViewModel>(() => throw new InvalidOperationException("The start window's code is broken."))
            .Add(() => viewModel);

        // Act
        await StartAsync(services, new InMemoryCrashReportStore(), desktop => desktop.MainWindow is MainWindow);

        // Assert
        viewModel.UpdateStatusText.ShouldBe("Nie udało się sprawdzić aktualizacji: nieoczekiwany błąd. Program działa dalej w wersji —.");
    }

    [Fact]
    public async Task Wire_NothingToWaitFor_ReturnsBeforeTheHandOver()
    {
        // Arrange: no update check and no minimum time, so nothing makes the start wait.
        FakeServiceProvider services = new FakeServiceProvider()
            .Add<StartWindowViewModel>(() => throw new InvalidOperationException("The start window's code is broken."))
            .Add(() => new InstalledAppVersion("0.2.0"))
            .Add(() => ViewModelBuilder.WithASavedGame().MainWindow());

        Window mainWindowAfterWire = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();

                // Act
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    return start;
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: the lifetime shows the start window only after Wire returns.
        mainWindowAfterWire.ShouldBeOfType<StartWindow>();
    }

    [Fact]
    public async Task Wire_AMainWindowThatCannotBeBuilt_EndsTheAppWithAnErrorCode()
    {
        // Arrange
        FakeServiceProvider services = Services(
            ViewModelBuilder.DevelopmentBuildCheck(),
            () => throw new InvalidOperationException("The main window's code is broken."));
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();

        await _fixture.Session.Dispatch(
            async () =>
            {
                // Act
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(desktop.Shutdown)));
                }
                finally
                {
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: nothing is left to show, and the log holds the reason.
        desktop.Received(1).Shutdown(1);
    }

    [Fact]
    public async Task Wire_AMainWindowThatCannotBeBuilt_IsAskedAboutAtTheNextStart()
    {
        // Arrange
        InMemoryCrashReportStore store = new();
        FakeServiceProvider services = Services(
            ViewModelBuilder.DevelopmentBuildCheck(),
            () => throw new InvalidOperationException("The main window's code is broken."));

        // Act
        await StartAsync(services, store, desktop => desktop.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(desktop.Shutdown)));

        // Assert: the app ends with no throw, and the player sees the same as after a crash.
        store.Marker.ShouldNotBeNull().Failure.ShouldSatisfyAllConditions(
            failure => failure.Step.ShouldBe("open the main window"),
            failure => failure.Code.ShouldBe("App.MainWindowFailed"),
            failure => failure.Exception.ShouldNotBeNull().Message.ShouldBe("The main window's code is broken."));
    }

    [Theory]
    [InlineData("CloseErrorReportButton")]
    [InlineData(null)]
    public async Task Wire_AfterACrash_AsksOnceOverTheStartWindowAndDecliningSendsNothing(string? declineButton)
    {
        // Arrange
        ViewModelBuilder reports = new();
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        int mainWindowsBuilt = 0;
        FakeServiceProvider services = Services(
                ViewModelBuilder.DevelopmentBuildCheck(),
                () =>
                {
                    mainWindowsBuilt++;
                    return ViewModelBuilder.WithASavedGame().MainWindow();
                })
            .Add(reports.ErrorReport);

        (string? StartText, bool Question, string? Preview, int BuiltMeanwhile, bool MarkerMeanwhile, bool HandedOver) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.OwnedWindows.Count > 0);
                    ErrorReportWindow question = start.OwnedWindows.ShouldHaveSingleItem().ShouldBeOfType<ErrorReportWindow>();
                    string? startText = start.FindControl<TextBlock>("StartStatusText")?.Text;
                    bool asks = question.FindControl<TextBlock>("CrashQuestionText").ShouldNotBeNull().IsEffectivelyVisible;
                    string? preview = question.FindControl<TextBox>("EventPreviewBox")?.Text;
                    int builtMeanwhile = mainWindowsBuilt;
                    bool markerMeanwhile = store.Marker is not null;

                    // Act: the button, or the window's own close.
                    if (declineButton is null)
                    {
                        question.Close();
                    }
                    else
                    {
                        question.FindControl<Button>(declineButton).ShouldNotBeNull().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }

                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    return (startText, asks, preview, builtMeanwhile, markerMeanwhile, desktop.MainWindow is MainWindow);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.StartText.ShouldBe("Czekam na Twoją odpowiedź w oknie raportu…");
        state.Question.ShouldBeTrue();
        state.Preview.ShouldNotBeNull().ShouldContain("the last run crashed");
        state.BuiltMeanwhile.ShouldBe(0);
        state.MarkerMeanwhile.ShouldBeFalse();
        state.HandedOver.ShouldBeTrue();
        store.Marker.ShouldBeNull();
        reports.SendReportHandler.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task Wire_AfterACrashWithNothingToWaitFor_AsksOverTheStartWindow()
    {
        // Arrange: a question over a window that is not shown yet fails, and the app goes on without it.
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = new FakeServiceProvider()
            .Add<StartWindowViewModel>(() => throw new InvalidOperationException("The start window's code is broken."))
            .Add(() => new InstalledAppVersion("0.2.0"))
            .Add(() => ViewModelBuilder.WithASavedGame().MainWindow())
            .Add(new ViewModelBuilder().ErrorReport);

        // Act
        (Window Owner, Window Question) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.OwnedWindows.Count > 0);
                    Window question = start.OwnedWindows[0];
                    question.Close();
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    return (start, question);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.Owner.ShouldBeOfType<StartWindow>();
        state.Question.ShouldBeOfType<ErrorReportWindow>();
    }

    [Fact]
    public async Task Wire_TheStartWindowClosesBeforeTheStartGoesOn_KeepsTheQuestionForTheNextStart()
    {
        // Arrange: nobody saw the question yet, so the crash must still be there at the next start.
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = new FakeServiceProvider()
            .Add<StartWindowViewModel>(() => throw new InvalidOperationException("The start window's code is broken."))
            .Add(() => ViewModelBuilder.WithASavedGame().MainWindow())
            .Add(new ViewModelBuilder().ErrorReport);

        await _fixture.Session.Dispatch(
            () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    // Act
                    start.Close();
                    Dispatcher.UIThread.RunJobs();
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        store.Marker.ShouldNotBeNull();
    }

    [Fact]
    public async Task Wire_TheStartWindowClosesWhileTheQuestionIsOpen_NeverOpensTheMainWindow()
    {
        // Arrange: a Windows shutdown closes every window, and the app must not open a new one then.
        int mainWindowsBuilt = 0;
        FakeServiceProvider services = Services(
                ViewModelBuilder.DevelopmentBuildCheck(),
                () =>
                {
                    mainWindowsBuilt++;
                    return ViewModelBuilder.WithASavedGame().MainWindow();
                })
            .Add(new ViewModelBuilder().ErrorReport);
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };

        // Act
        await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.OwnedWindows.Count > 0);
                    PlayersClose.Request(start, WindowCloseReason.OSShutdown);
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                }
                finally
                {
                    if (desktop.MainWindow is MainWindow opened)
                    {
                        opened.Close();
                    }

                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        mainWindowsBuilt.ShouldBe(0);
    }

    [Fact]
    public async Task Wire_AReportWindowThatBreaksWhileItAsks_LeavesNoNewQuestion()
    {
        // Arrange: a click handler's exception reaches the recorder through Main, never the code around the dialog.
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        CrashRecorder recorder = store.Recorder();
        FakeServiceProvider services = Services(
                ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow())
            .Add(new ViewModelBuilder().ErrorReport);

        (bool KeptMeanwhile, bool KeptLater) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, recorder, startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.OwnedWindows.Count > 0);

                    // Act
                    recorder.Record(new InvalidOperationException("the report window broke"));
                    bool keptMeanwhile = store.Marker is not null;
                    start.OwnedWindows[0].Close();
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    recorder.Record(new InvalidOperationException("the main window broke"));
                    return (keptMeanwhile, store.Marker is not null);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.KeptMeanwhile.ShouldBeFalse();
        state.KeptLater.ShouldBeTrue();
    }

    [Fact]
    public async Task Wire_AQuestionThatCannotBeShown_StillOpensTheMainWindow()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("The report's code is broken.");
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = Services(
                ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow())
            .Add<ErrorReportViewModel>(() => throw bug)
            .Add<ILoggerFactory>(() => loggerFactory);

        // Act
        await StartAsync(services, store, desktop => desktop.MainWindow is MainWindow);

        // Assert
        store.Marker.ShouldBeNull();
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task Wire_AnUpdateThatEndsTheApp_KeepsTheQuestionForTheNewVersion()
    {
        // Arrange
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = Services(
            ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
            () => ViewModelBuilder.WithASavedGame().MainWindow(),
            ViewModelBuilder.InstallAnswering(Result.Success()));

        // Act
        await StartAsync(
            services, store, desktop => desktop.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(desktop.Shutdown)));

        // Assert
        store.Marker.ShouldNotBeNull();
    }

    [Fact]
    public async Task Wire_AStartViewModelThatCannotBeBuilt_OffersAReportNextToTheReason()
    {
        // Arrange
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        FakeServiceProvider services = new FakeServiceProvider()
            .Add<StartWindowViewModel>(() => throw new InvalidOperationException("The start window's code is broken."))
            .Add(() => new InstalledAppVersion("0.2.0"))
            .Add(() => viewModel);

        // Act
        await StartAsync(services, new InMemoryCrashReportStore(), desktop => desktop.MainWindow is MainWindow);

        // Assert
        viewModel.UpdateReport.IsVisible.ShouldBeTrue();
        viewModel.UpdateReport.EventText.ShouldContain("AppUpdate.Unexpected");
        viewModel.UpdateReport.EventText.ShouldContain("The start window's code is broken.");
    }

    [Fact]
    public async Task Wire_AFailedInstallWithTheConsentToCrashReports_OffersTheInstallersLogAndSendsNothingWithoutAClick()
    {
        // Arrange: only a crash goes out with no click (owner decision 3 on #1675), so a failed update waits for the player (#1723).
        ViewModelBuilder consent = WithConsent(crashReports: true, usageStatistics: false);
        ViewModelBuilder main = ViewModelBuilder.WithASavedGame();
        MainWindowViewModel viewModel = main.MainWindow();
        FakeServiceProvider services = WithConsentServices(
            Services(
                ViewModelBuilder.CheckAnswering(AppUpdateCheckResponse.UpdateAvailable(Update)),
                () => viewModel,
                ViewModelBuilder.InstallAnswering(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(5)))),
            consent);

        // Act
        await StartAsync(services, new InMemoryCrashReportStore(), desktop => desktop.MainWindow is MainWindow);

        // Assert
        viewModel.UpdateReport.IsVisible.ShouldBeTrue();
        viewModel.UpdateReport.LogText.ShouldBe(ViewModelBuilder.InstallerLogText);
        viewModel.UpdateReport.EventText.ShouldContain("AppUpdate.InstallerFailed");
        main.SentReports.ShouldBeEmpty();
        consent.SentReports.ShouldBeEmpty();
    }

    [Fact]
    public async Task Wire_AWindowsShutdownDuringARun_IsHeldUntilTheRunEnds()
    {
        // Arrange: Windows' shutdown or log-off reaches the lifetime before any window closes.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<GameLaunchingResponse>>(launch.Task));
        MainWindowViewModel viewModel = builder.MainWindow();
        FakeServiceProvider services = Services(ViewModelBuilder.DevelopmentBuildCheck(), () => viewModel);

        (bool HeldBefore, bool HeldDuring, bool HeldAfter) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();

                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow && viewModel.PatchAndPlay.PlayCommand.CanExecute(null));
                    bool heldBefore = RequestShutdown(desktop);

                    // Act
                    Task run = viewModel.PatchAndPlay.PlayAsync();
                    await WaitUntil(() => builder.LaunchHandler.ReceivedCalls().Any());
                    bool heldDuring = RequestShutdown(desktop);

                    launch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                    await run;
                    return (heldBefore, heldDuring, RequestShutdown(desktop));
                }
                finally
                {
                    launch.TrySetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                    desktop.MainWindow?.ForceClose();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.HeldBefore.ShouldBeFalse();
        state.HeldDuring.ShouldBeTrue();
        state.HeldAfter.ShouldBeFalse();
    }

    [Fact]
    public async Task Wire_TheMainWindowClosedDuringTheDownload_LetsTheAppEnd()
    {
        // Arrange: Avalonia raises the shutdown question again when the last window closes. A "hold" there
        // would leave the app running with no window (#1381).
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame().DownloadingUntilCancelled();
        MainWindowViewModel viewModel = builder.MainWindow();
        FakeServiceProvider services = Services(ViewModelBuilder.DevelopmentBuildCheck(), () => viewModel);

        (bool HeldDuring, bool Closed, bool HeldAfterTheClose) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();

                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow && viewModel.PatchAndPlay.PlayCommand.CanExecute(null));
                    Task run = viewModel.PatchAndPlay.PlayAsync();
                    await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());
                    bool heldDuring = RequestShutdown(desktop);
                    bool closed = false;
                    desktop.MainWindow!.Closed += (_, _) => closed = true;

                    // Act: both in one turn of the UI thread, as in the app.
                    desktop.MainWindow.Close();
                    bool heldAfterTheClose = RequestShutdown(desktop);

                    await run;
                    return (heldDuring, closed, heldAfterTheClose);
                }
                finally
                {
                    desktop.MainWindow?.ForceClose();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.HeldDuring.ShouldBeFalse();
        state.Closed.ShouldBeTrue();
        state.HeldAfterTheClose.ShouldBeFalse();
    }

    [Fact]
    public async Task Wire_TheInstallersRestart_PassesTheFlagToTheCheck()
    {
        // Arrange
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> check = ViewModelBuilder.DevelopmentBuildCheck();
        FakeServiceProvider services = Services(check, () => ViewModelBuilder.WithASavedGame().MainWindow());

        await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();

                // Act
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: true, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        await check.Received(1).Handle(new CheckForAppUpdateQuery("0.2.0", true), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Wire_TheAppEnds_KeepsTheTextThePlayerCopied()
    {
        // Arrange
        IClipboardKeeper keeper = Substitute.For<IClipboardKeeper>();
        FakeServiceProvider services = Services(
                ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow())
            .Add(() => keeper);

        (int WhileItRuns, int AfterTheEnd) calls = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    int whileItRuns = keeper.ReceivedCalls().Count();

                    // Act
                    desktop.Exit += Raise.EventWith(desktop, new ControlledApplicationLifetimeExitEventArgs(0));
                    return (whileItRuns, keeper.ReceivedCalls().Count());
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        calls.WhileItRuns.ShouldBe(0);
        calls.AfterTheEnd.ShouldBe(1);
    }

    [Fact]
    public void Wire_WithoutALifetime_Throws()
    {
        Should.Throw<ArgumentNullException>(
            () => AppStart.Wire(null!, new FakeServiceProvider(), new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero));
    }

    [Fact]
    public async Task Wire_TheStartRunFaults_WritesTheExceptionToTheLog()
    {
        // Arrange: the main window cannot be built, and the end of the app that follows throws too.
        using CapturingLoggerFactory loggerFactory = new();
        FakeServiceProvider services = Services(
                ViewModelBuilder.DevelopmentBuildCheck(),
                () => throw new InvalidOperationException("The main window's code is broken."))
            .Add<ILoggerFactory>(() => loggerFactory);
        IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
        InvalidOperationException bug = new("a bug in the lifetime");
        desktop.When(lifetime => lifetime.Shutdown(1)).Do(_ => throw bug);

        CapturingLoggerFactory.LogEntry[] logged = await _fixture.Session.Dispatch(
            async () =>
            {
                // Act: nothing awaits the start run, so only Forget can log its fault (#1672).
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => loggerFactory.Entries.Any(entry => entry.Exception == bug));
                }
                finally
                {
                    start.Close();
                }

                return loggerFactory.Entries.Where(entry => entry.Exception == bug).ToArray();
            },
            CancellationToken.None);

        // Assert
        logged.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void Wire_WithoutTheAppScope_Throws()
    {
        Should.Throw<ArgumentNullException>(
            () => AppStart.Wire(Substitute.For<IClassicDesktopStyleApplicationLifetime>(), null!, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero));
    }

    [Fact]
    public async Task Wire_AfterACrashWithTheConsentToReports_SendsItWithNoQuestionAndTheMainWindowShowsItsNumber()
    {
        // Arrange
        ViewModelBuilder consent = WithConsent(crashReports: true, usageStatistics: false);
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        FakeServiceProvider services = WithConsentServices(Services(ViewModelBuilder.DevelopmentBuildCheck(), () => viewModel), consent);

        // Act: a question would wait for the player, so the hand-over alone shows that none was asked.
        bool crashPanelShown = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    MainWindow main = (MainWindow)desktop.MainWindow;
                    return main.FindControl<StackPanel>("CrashReportPanel").ShouldNotBeNull().IsEffectivelyVisible;
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        crashPanelShown.ShouldBeTrue();
        store.Marker.ShouldBeNull();
        JsonDocument.Parse(consent.SentReports.ShouldHaveSingleItem().EventJson).RootElement
            .GetProperty("tags").GetProperty("send").GetString().ShouldBe("auto");
        viewModel.CrashReport.SentText.ShouldNotBeNull().ShouldContain(consent.SentReports[0].ReportNumber);
    }

    [Fact]
    public async Task Wire_AfterACrashWithTheConsentAndNoNetwork_OpensTheMainWindowWithTheReportToSendAgain()
    {
        // Arrange: no network at start is the common way the automatic send fails.
        ViewModelBuilder consent = WithConsent(crashReports: true, usageStatistics: false);
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        consent.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        MainWindowViewModel viewModel = ViewModelBuilder.WithASavedGame().MainWindow();
        FakeServiceProvider services = WithConsentServices(Services(ViewModelBuilder.DevelopmentBuildCheck(), () => viewModel), consent);

        // Act
        (string? StartText, bool Panel, string? Heading) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => consent.SendReportHandler.ReceivedCalls().Any());
                    string? startText = start.FindControl<TextBlock>("StartStatusText")?.Text;
                    answer.SetResult(Result.Failure(DomainErrors.ErrorReport.NetworkError("no such host")));
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    MainWindow main = (MainWindow)desktop.MainWindow;
                    return (
                        startText,
                        main.FindControl<StackPanel>("CrashReportPanel").ShouldNotBeNull().IsEffectivelyVisible,
                        main.FindControl<TextBlock>("LastRunCrashedText").ShouldNotBeNull().Text);
                }
                finally
                {
                    answer.TrySetResult(Result.Success());
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        shown.StartText.ShouldBe("Wysyłam raport o ostatnim błędzie…");
        shown.Panel.ShouldBeTrue();
        shown.Heading.ShouldBe("Ostatnio aplikacja zamknęła się z błędem.");
        viewModel.CrashReport.IsFailed.ShouldBeTrue();
        viewModel.CrashReport.SendText.ShouldBe("Wyślij ponownie");
        consent.SentReports.ShouldHaveSingleItem();
        store.Marker.ShouldBeNull();
    }

    [Fact]
    public async Task Wire_ACrashDuringTheAutomaticSend_LeavesNoMarkerAndALaterOneDoes()
    {
        // Arrange: a crash that repeats during the send must not keep the player from the settings switch (spec 0021).
        ViewModelBuilder consent = WithConsent(crashReports: true, usageStatistics: false);
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        consent.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        CrashRecorder recorder = store.Recorder();
        FakeServiceProvider services = WithConsentServices(
            Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent);

        // Act
        (bool KeptMeanwhile, bool KeptLater) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, recorder, startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => consent.SendReportHandler.ReceivedCalls().Any());
                    recorder.Record(new InvalidOperationException("the start window broke during the send"));
                    bool keptMeanwhile = store.Marker is not null;
                    answer.SetResult(Result.Success());
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    recorder.Record(new InvalidOperationException("the main window broke"));
                    return (keptMeanwhile, store.Marker is not null);
                }
                finally
                {
                    answer.TrySetResult(Result.Success());
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        state.KeptMeanwhile.ShouldBeFalse();
        state.KeptLater.ShouldBeTrue();
    }

    [Fact]
    public async Task Wire_AStartWithNoConsentAndNoCrash_DeletesAStatisticsFileAnEarlierRunLeft()
    {
        // Arrange
        ViewModelBuilder consent = WithConsent(crashReports: false, usageStatistics: false);
        consent.UsageSessions.Record = new UsageSessionRecord("0.2.0", Guid.NewGuid(), Current: null, []);
        FakeServiceProvider services = WithConsentServices(
            Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent);

        // Act
        await StartAsync(services, new InMemoryCrashReportStore(), desktop => desktop.MainWindow is MainWindow);

        // Assert
        consent.UsageSessions.Record.ShouldBeNull();
    }

    [Fact]
    public async Task Wire_AfterACrashWithTheConsentToStatistics_ClosesTheLastSessionAsCrashed()
    {
        // Arrange: the crash marker of this start is what tells a crash from a killed process.
        ViewModelBuilder consent = WithConsent(crashReports: false, usageStatistics: true);
        consent.UsageSessions.Record = new UsageSessionRecord(
            "0.1.1",
            Guid.NewGuid(),
            new UsageSessionState(Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(-1), EndedAt: null, IsInitSent: true),
            []);
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = WithConsentServices(
            Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent);

        // Act
        await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.OwnedWindows.Count > 0);
                    start.OwnedWindows[0].Close();
                    await WaitUntil(() => desktop.MainWindow is MainWindow && consent.SentSessions.Count >= 2);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        consent.SentSessions.Select(update => update.Status).ShouldBe([UsageSessionStatus.Crashed, UsageSessionStatus.Ok]);
    }

    [Fact]
    public async Task Wire_TheAppEndsWithStatisticsOn_WritesTheCleanEnd()
    {
        // Arrange
        ViewModelBuilder consent = WithConsent(crashReports: false, usageStatistics: true);
        FakeServiceProvider services = WithConsentServices(
                Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent)
            .Add(() => Substitute.For<IClipboardKeeper>());

        // Act
        bool endWritten = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow && consent.UsageSessions.Record is { Current: not null });
                    desktop.Exit += Raise.EventWith(desktop, new ControlledApplicationLifetimeExitEventArgs(0));
                    return consent.UsageSessions.Record is { Current.EndedAt: not null };
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: without it every run would be counted as killed.
        endWritten.ShouldBeTrue();
    }

    [Fact]
    public async Task Wire_AQuestionThatCannotBeBuilt_KeepsTheMainWindowAndBothConsentsOff()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("The question's code is broken.");
        ViewModelBuilder consent = new();
        FakeServiceProvider services = WithConsentServices(
                Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent)
            .Add<ConsentViewModel>(() => throw bug)
            .Add<ILoggerFactory>(() => loggerFactory);

        // Act
        int questions = await QuestionsOverTheMainWindowAsync(services);

        // Assert: "asked" is written first, so a broken question does not come back at every start.
        questions.ShouldBe(0);
        consent.Consent.IsQuestionDue.ShouldBeFalse();
        consent.Consent.AllowsCrashReports.ShouldBeFalse();
        consent.Consent.AllowsUsageStatistics.ShouldBeFalse();
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task Wire_AfterACrashWithOnlyTheConsentToStatistics_StillAsksAboutTheReport()
    {
        // Arrange: each box turns on only its own purpose.
        ViewModelBuilder consent = WithConsent(crashReports: false, usageStatistics: true);
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = WithConsentServices(
            Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent);

        // Act
        bool asked = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.OwnedWindows.Count > 0);
                    bool isReportWindow = start.OwnedWindows[0] is ErrorReportWindow;
                    start.OwnedWindows[0].Close();
                    await WaitUntil(() => desktop.MainWindow is MainWindow && consent.SentSessions.Count > 0);
                    return isReportWindow;
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: the report needed the player.
        asked.ShouldBeTrue();
        consent.SentReports.ShouldBeEmpty();
        consent.SentSessions.ShouldContain(update => update.Status == UsageSessionStatus.Ok);
    }

    [Fact]
    public async Task Wire_AFreshInstall_AsksForTheTwoConsentsOverTheMainWindowAfterTheHandOver()
    {
        // Arrange
        ViewModelBuilder consent = new();
        using CapturingLoggerFactory loggerFactory = new();
        FakeServiceProvider services = WithConsentServices(
                Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent)
            .Add<ILoggerFactory>(() => loggerFactory);

        // Act
        (bool OverTheMainWindow, bool HandedOverFirst, string? Saved) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow { OwnedWindows.Count: > 0 });
                    Window question = desktop.MainWindow!.OwnedWindows.ShouldHaveSingleItem();
                    bool handedOverFirst = loggerFactory.Entries.Any(entry => entry.Message == AppStart.HandOverLogMessage);
                    string? saved = consent.ConsentFile.Contents;
                    question.Close();
                    return (question is ConsentWindow, handedOverFirst, saved);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: "asked, both off" is on disk before the question shows, and nothing went out.
        state.OverTheMainWindow.ShouldBeTrue();
        state.HandedOverFirst.ShouldBeTrue();
        state.Saved.ShouldNotBeNull().ShouldContain("\"textVersion\": 1");
        consent.Consent.IsQuestionDue.ShouldBeFalse();
        consent.Consent.AllowsCrashReports.ShouldBeFalse();
        consent.Consent.AllowsUsageStatistics.ShouldBeFalse();
        consent.SentSessions.ShouldBeEmpty();
        consent.UsageSessions.WriteCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wire_TheStatisticsBoxChangedAfterAFailedDalejAndTheXUsed_FollowsTheBoxAsLastSeen(bool isTickedAtTheClose)
    {
        // Arrange: the app takes the statistics twice, to close the last run and to start this one.
        ViewModelBuilder consent = new();
        int statisticsTaken = 0;
        FakeServiceProvider services = WithConsentServices(
                Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent)
            .Add(() =>
            {
                statisticsTaken++;
                return consent.Statistics;
            });

        // Act
        await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, new InMemoryCrashReportStore().Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow { OwnedWindows.Count: > 0 });
                    Window question = desktop.MainWindow!.OwnedWindows.ShouldHaveSingleItem();
                    CheckBox statisticsBox = question.FindControl<CheckBox>("UsageStatisticsBox")!;
                    consent.ConsentFile.WriteFailure = new IOException("the disk is full");
                    statisticsBox.IsChecked = !isTickedAtTheClose;
                    question.FindControl<Button>("ConsentContinueButton")!.Command!.Execute(null);
                    statisticsBox.IsChecked = isTickedAtTheClose;
                    PlayersClose.Request(question);
                    // The send runs on a pool thread, after the statistics were taken.
                    await WaitUntil(() => statisticsTaken == 2 && (!isTickedAtTheClose || consent.SentSessions.Count > 0));
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert
        consent.SentSessions.Count.ShouldBe(isTickedAtTheClose ? 1 : 0);
        (consent.UsageSessions.WriteCount > 0).ShouldBe(isTickedAtTheClose);
    }

    [Fact]
    public async Task Wire_AnAnswerOnDisk_IsReadAtStartSoTheCrashGoesOutWithNoQuestion()
    {
        // Arrange: a store nothing has loaded, as the app's container gives it.
        ViewModelBuilder consent = WithConsent(crashReports: true, usageStatistics: false);
        ConsentStore unloaded = new(consent.ConsentFile, TimeProvider.System, NullLogger<ConsentStore>.Instance);
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = WithConsentServices(
                Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent)
            .Add(() => unloaded);

        // Act
        int questions = await QuestionsOverTheMainWindowAsync(services, store);

        // Assert: the answer was neither asked again nor written over.
        questions.ShouldBe(0);
        consent.ConsentFile.WriteCount.ShouldBe(0);
        unloaded.AllowsCrashReports.ShouldBeTrue();
        consent.SentReports.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Wire_AConsentingPlayersStart_KeepsTheInstallationIdOfThisVersion()
    {
        // Arrange: one store nothing has loaded, shared by the start and the statistics, as in the app's scope.
        ViewModelBuilder consent = WithConsent(crashReports: false, usageStatistics: true);
        ConsentStore unloaded = new(consent.ConsentFile, TimeProvider.System, NullLogger<ConsentStore>.Instance);
        Guid installationId = Guid.NewGuid();
        consent.UsageSessions.Record = new UsageSessionRecord(
            "0.2.0", installationId, new UsageSessionState(Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, IsInitSent: true), []);
        UsageStatisticsSession statistics = new(
            unloaded,
            new UsageSessionTracker(consent.UsageSessions, consent.SendSessionHandler, TimeProvider.System, NullLogger<UsageSessionTracker>.Instance),
            new InstalledAppVersion("0.2.0"),
            NullLogger<UsageStatisticsSession>.Instance);
        FakeServiceProvider services = WithConsentServices(
                Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent)
            .Add(() => unloaded)
            .Add(() => statistics);

        // Act
        await StartAsync(services, new InMemoryCrashReportStore(), desktop => desktop.MainWindow is MainWindow);
        await WaitUntil(() => consent.SentSessions.Count > 0);

        // Assert: the last run's session was closed under the answer on disk, not deleted as if there were none.
        consent.UsageSessions.DeleteCount.ShouldBe(0);
        consent.UsageSessions.Record.ShouldNotBeNull().InstallationId.ShouldBe(installationId);
    }

    [Fact]
    public async Task Wire_StatisticsThatCannotBeBuilt_StillOpenTheMainWindowAndLogTwoErrors()
    {
        // Arrange: both the close of the last session and the start of this one meet the broken service.
        using CapturingLoggerFactory loggerFactory = new();
        InvalidOperationException bug = new("The statistics' code is broken.");
        FakeServiceProvider services = WithConsentServices(
                Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()),
                WithConsent(crashReports: false, usageStatistics: true))
            .Add<UsageStatisticsSession>(() => throw bug)
            .Add<ILoggerFactory>(() => loggerFactory);

        // Act
        await StartAsync(services, new InMemoryCrashReportStore(), desktop => desktop.MainWindow is MainWindow);

        // Assert
        loggerFactory.Entries.Count(entry => entry.Exception == bug).ShouldBe(2);
    }

    [Fact]
    public async Task Wire_AnAskedWriteThatFails_ShowsNoQuestion()
    {
        // Arrange: a question that could not be recorded could come back at every start.
        ViewModelBuilder consent = new();
        consent.ConsentFile.WriteFailure = new UnauthorizedAccessException("read-only");
        FakeServiceProvider services = WithConsentServices(
            Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent);

        // Act
        int questions = await QuestionsOverTheMainWindowAsync(services);

        // Assert
        questions.ShouldBe(0);
    }

    [Fact]
    public async Task Wire_AfterAWithdrawalTheLastRunCouldNotWrite_AsksAboutTheCrashAndForTheConsentsAgain()
    {
        // Arrange: the last run took the crash reports back on a full disk and deleted the answer instead (#1737).
        ViewModelBuilder consent = WithConsent(crashReports: true, usageStatistics: true);
        ConsentStore lastRun = new(consent.ConsentFile, TimeProvider.System, NullLogger<ConsentStore>.Instance);
        consent.ConsentFile.WriteFailure = new IOException("the disk is full");
        lastRun.SetCrashReports(false);
        consent.ConsentFile.WriteFailure = null;
        InMemoryCrashReportStore store = new() { Marker = InMemoryCrashReportStore.Crash() };
        FakeServiceProvider services = WithConsentServices(
            Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent);

        // Act
        (bool AskedAboutTheCrash, bool AskedForConsents) state = await _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => start.OwnedWindows.Count > 0);
                    bool askedAboutTheCrash = start.OwnedWindows[0] is ErrorReportWindow;
                    start.OwnedWindows[0].Close();
                    await WaitUntil(() => desktop.MainWindow is MainWindow { OwnedWindows.Count: > 0 });
                    Window question = desktop.MainWindow!.OwnedWindows[0];
                    bool askedForConsents = question is ConsentWindow;
                    question.Close();
                    return (askedAboutTheCrash, askedForConsents);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

        // Assert: nothing went out before the player answered.
        state.AskedAboutTheCrash.ShouldBeTrue();
        state.AskedForConsents.ShouldBeTrue();
        consent.SentReports.ShouldBeEmpty();
        consent.SentSessions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Wire_AnAnswerInUse_ShowsNoQuestionAndStartsTheStatisticsItAllows()
    {
        // Arrange
        ViewModelBuilder consent = WithConsent(crashReports: false, usageStatistics: true);
        FakeServiceProvider services = WithConsentServices(
            Services(ViewModelBuilder.DevelopmentBuildCheck(), () => ViewModelBuilder.WithASavedGame().MainWindow()), consent);

        // Act
        int questions = await QuestionsOverTheMainWindowAsync(services);
        await WaitUntil(() => consent.SentSessions.Count > 0);

        // Assert
        questions.ShouldBe(0);
        UsageSessionUpdate first = consent.SentSessions.ShouldHaveSingleItem();
        first.Init.ShouldBeTrue();
        first.Status.ShouldBe(UsageSessionStatus.Ok);
    }

    public AppStartTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static FakeServiceProvider Services(
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> check,
        Func<MainWindowViewModel> mainWindow,
        ICommandHandler<InstallAppUpdateCommand, Result>? install = null)
    {
        StartWindowViewModel? startWindow = null;
        return new FakeServiceProvider()
            .Add(() => startWindow ??= ViewModelBuilder.StartWindow(check, install))
            .Add(() => new InstalledAppVersion("0.2.0"))
            .Add(mainWindow);
    }

    /// <summary>Starts the app and waits for how it ends.</summary>
    private Task StartAsync(
        FakeServiceProvider services,
        InMemoryCrashReportStore store,
        Func<IClassicDesktopStyleApplicationLifetime, bool> hasEnded,
        [CallerArgumentExpression(nameof(hasEnded))] string expression = "") =>
        _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, store.Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow!;
                start.Show();
                try
                {
                    await WaitUntil(() => hasEnded(desktop), expression: expression);
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

    private static ViewModelBuilder WithConsent(bool crashReports, bool usageStatistics)
    {
        ViewModelBuilder builder = new();
        builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports, usageStatistics);
        return builder;
    }

    /// <summary>The consent services of the app's scope; the other tests leave them out, as an app with no consent would.</summary>
    private static FakeServiceProvider WithConsentServices(FakeServiceProvider services, ViewModelBuilder consent) =>
        services
            .Add(() => consent.Consent)
            .Add(consent.ConsentQuestion)
            .Add(() => consent.Statistics)
            .Add(consent.ErrorReport);

    /// <summary>How many windows the main window owns a moment after the hand-over.</summary>
    private Task<int> QuestionsOverTheMainWindowAsync(FakeServiceProvider services, InMemoryCrashReportStore? crashes = null) =>
        _fixture.Session.Dispatch(
            async () =>
            {
                IClassicDesktopStyleApplicationLifetime desktop = Substitute.For<IClassicDesktopStyleApplicationLifetime>();
                AppStart.Wire(desktop, services, (crashes ?? new InMemoryCrashReportStore()).Recorder(), startedAfterFailedInstall: false, TimeSpan.Zero);
                Window start = desktop.MainWindow.ShouldNotBeNull();
                start.Show();
                try
                {
                    await WaitUntil(() => desktop.MainWindow is MainWindow);
                    await Task.Delay(TimeSpan.FromMilliseconds(200));
                    return desktop.MainWindow!.OwnedWindows.Count;
                }
                finally
                {
                    desktop.MainWindow?.Close();
                    start.Close();
                }
            },
            CancellationToken.None);

    private static bool RequestShutdown(IClassicDesktopStyleApplicationLifetime desktop)
    {
        ShutdownRequestedEventArgs request = new();
        desktop.ShutdownRequested += Raise.EventWith(desktop, request);
        return request.Cancel;
    }
}

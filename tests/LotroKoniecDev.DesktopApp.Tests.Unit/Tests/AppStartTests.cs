using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Presentation.Views;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.FromHours(1));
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
                    desktop.MainWindow?.Close();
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
                AppStart.Wire(desktop, services, startedAfterFailedInstall: true, TimeSpan.Zero);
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
    public void Wire_WithoutALifetime_Throws()
    {
        Should.Throw<ArgumentNullException>(
            () => AppStart.Wire(null!, new FakeServiceProvider(), startedAfterFailedInstall: false, TimeSpan.Zero));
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

        // The action returns a value, so the session awaits the whole of it, the wait included.
        CapturingLoggerFactory.LogEntry[] logged = await _fixture.Session.Dispatch(
            async () =>
            {
                // Act: nothing awaits the start run, so only Forget can log its fault (#1672).
                AppStart.Wire(desktop, services, startedAfterFailedInstall: false, TimeSpan.Zero);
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
            () => AppStart.Wire(Substitute.For<IClassicDesktopStyleApplicationLifetime>(), null!, startedAfterFailedInstall: false, TimeSpan.Zero));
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

    private static bool RequestShutdown(IClassicDesktopStyleApplicationLifetime desktop)
    {
        ShutdownRequestedEventArgs request = new();
        desktop.ShutdownRequested += Raise.EventWith(desktop, request);
        return request.Cancel;
    }

    /// <summary>
    /// Awaiting on the UI thread lets the headless dispatcher run its timers; a blocking wait would not.
    /// </summary>
    private static async Task WaitUntil(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
        }
    }
}

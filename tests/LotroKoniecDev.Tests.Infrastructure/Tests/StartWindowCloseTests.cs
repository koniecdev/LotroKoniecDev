using Avalonia.Controls;
using Avalonia.Threading;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Tests.Infrastructure.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The player's close of the start window on a real, hidden Avalonia window (owner decision of
/// 2026-12-08 on #1679): Windows' close message, which Alt+F4 and the taskbar send, does nothing while
/// the update checks or downloads, and closes the window while the installer runs. The headless
/// platform cannot send that close, so it is tested here.
/// </summary>
[Collection(AvaloniaWin32Collection.Name)]
public sealed class StartWindowCloseTests
{
    private static readonly AvailableAppUpdate Update = new(
        new DesktopVersion(0, 3, 0),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe"),
        new Uri("https://github.com/koniecdev/LotroKoniecDev/releases/download/desktop-v0.3.0/LotroPoPolsku-Setup-0.3.0.exe.sha256"));

    private readonly AvaloniaWin32Fixture _fixture;

    [Theory]
    [InlineData(StartPhase.Checking, false)]
    [InlineData(StartPhase.Downloading, false)]
    [InlineData(StartPhase.StartingInstaller, false)]
    [InlineData(StartPhase.WaitingForInstaller, true)]
    public void CloseMessage_InEachPhaseOfTheUpdate_ClosesTheWindowOnlyWhileTheInstallerRuns(StartPhase phase, bool closes)
    {
        bool closed = _fixture.Run(() =>
        {
            // Arrange
            SynchronizationContext? previousContext = SynchronizationContext.Current;
            InstallSynchronizationContext();
            HeldStep check = new(phase == StartPhase.Checking);
            HeldInstall install = new(StagesUpTo(phase));
            StartWindowViewModel viewModel = new(
                check, install, new InstalledAppVersion("0.2.0"), new ProgressBarViewModel(), NullLogger<StartWindowViewModel>.Instance);
            StartWindow window = new() { DataContext = viewModel };
            bool windowClosed = false;
            window.Closed += (_, _) => windowClosed = true;
            IntPtr handle = window.TryGetPlatformHandle()!.Handle;
            Task<StartOutcome> run = viewModel.RunAsync(false);

            try
            {
                PumpUntil(() => viewModel.Phase == phase);

                // Act
                WindowCloseProbe.RequestClose(handle);
                Dispatcher.UIThread.RunJobs();
                return windowClosed;
            }
            finally
            {
                check.Release();
                install.End();
                PumpUntil(() => run.IsCompleted);
                if (!windowClosed)
                {
                    window.Close();
                }

                // The fixture's thread is shared with other tests, which must find it as it was.
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        });

        // Assert
        closed.ShouldBe(closes);
    }

    public StartWindowCloseTests(AvaloniaWin32Fixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>
    /// The fixture's thread runs Avalonia's dispatcher only when a test pumps it, so the view model's
    /// awaits and its stage reports come back on that thread, as in the app.
    /// </summary>
    private static void InstallSynchronizationContext()
    {
        if (SynchronizationContext.Current is not AvaloniaSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The start window's view model never reached the expected state.");
            }

            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    private static AppUpdateStage[] StagesUpTo(StartPhase phase) => phase switch
    {
        StartPhase.StartingInstaller => [AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller],
        StartPhase.WaitingForInstaller =>
            [AppUpdateStage.Downloading, AppUpdateStage.StartingInstaller, AppUpdateStage.WaitingForInstaller],
        _ => [AppUpdateStage.Downloading]
    };

    /// <summary>A check that finds the update, at once or only when the test releases it.</summary>
    private sealed class HeldStep : IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>>
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<Result<AppUpdateCheckResponse>> Handle(CheckForAppUpdateQuery query, CancellationToken cancellationToken)
        {
            await _released.Task;
            return Result.Success(AppUpdateCheckResponse.UpdateAvailable(Update));
        }

        public void Release() => _released.TrySetResult();

        public HeldStep(bool held)
        {
            if (!held)
            {
                Release();
            }
        }
    }

    /// <summary>An install that reports its stages, then runs until the test ends it with an error.</summary>
    private sealed class HeldInstall : ICommandHandler<InstallAppUpdateCommand, Result>
    {
        private readonly TaskCompletionSource<Result> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly AppUpdateStage[] _stages;

        public async ValueTask<Result> Handle(InstallAppUpdateCommand command, CancellationToken cancellationToken)
        {
            foreach (AppUpdateStage stage in _stages)
            {
                command.Stage?.Report(stage);
            }

            return await _end.Task;
        }

        public void End() => _end.TrySetResult(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(5)));

        public HeldInstall(AppUpdateStage[] stages)
        {
            _stages = stages;
        }
    }
}

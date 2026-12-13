using Avalonia.Controls.ApplicationLifetimes;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Presentation.Views;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// The app's first window (spec 0016): the start window runs the update check, and the update when
/// there is one, before anything of the main window is built (owner decision of 2026-12-08 on #1679).
/// The main window is built only at the hand-over, so a fault in it cannot stop the next update. After a
/// crash the app asks about a report in between (spec 0020).
/// </summary>
public static partial class AppStart
{
    /// <summary>The smoke test of the release workflow waits for this line in the app's log.</summary>
    public const string HandOverLogMessage = "The desktop app opened its main window";

    /// <summary>The start window stays at least this long, so a quick check does not flicker.</summary>
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// Call it from the lifetime's <c>Startup</c> event, before the lifetime shows its main window: that
    /// step shows the start window.
    /// </summary>
    /// <param name="appScope">The app-wide scope the view models come from.</param>
    public static void Wire(
        IClassicDesktopStyleApplicationLifetime desktop,
        IServiceProvider appScope,
        CrashRecorder crashRecorder,
        bool startedAfterFailedInstall,
        TimeSpan minimumDuration)
    {
        ArgumentNullException.ThrowIfNull(desktop);
        ArgumentNullException.ThrowIfNull(appScope);
        ArgumentNullException.ThrowIfNull(crashRecorder);

        ILogger logger = appScope.GetService<ILoggerFactory>()?.CreateLogger(typeof(AppStart)) ?? NullLogger.Instance;
        StartWindowViewModel? viewModel = ResolveStartViewModel(appScope, logger, out Exception? buildFailure);
        StartWindow startWindow = new() { DataContext = viewModel };
        desktop.MainWindow = startWindow;
        desktop.Exit += (_, _) => appScope.GetRequiredService<IClipboardKeeper>().KeepAfterExit();

        StartRun run = new(desktop, startWindow, appScope, crashRecorder, logger);
        run.RunAsync(viewModel, buildFailure, startedAfterFailedInstall, minimumDuration).Forget(logger);
    }

    /// <summary>
    /// A start view model that cannot be built is a bug, so the start goes on to the main window with
    /// the reason: „Graj” must keep working.
    /// </summary>
    private static StartWindowViewModel? ResolveStartViewModel(IServiceProvider appScope, ILogger logger, out Exception? failure)
    {
        failure = null;
        try
        {
            return appScope.GetRequiredService<StartWindowViewModel>();
        }
        catch (Exception ex)
        {
            LogStartFailed(logger, ex);
            failure = ex;
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The desktop app's start window failed; the update was not checked")]
    private static partial void LogStartFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The desktop app could not ask about its last crash")]
    private static partial void LogCrashQuestionFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = HandOverLogMessage)]
    private static partial void LogHandedOver(ILogger logger);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The desktop app could not open its main window")]
    private static partial void LogMainWindowFailed(ILogger logger, Exception exception);

    private sealed class StartRun
    {
        private readonly IClassicDesktopStyleApplicationLifetime _desktop;
        private readonly StartWindow _startWindow;
        private readonly IServiceProvider _appScope;
        private readonly CrashRecorder _crashRecorder;
        private readonly ILogger _logger;
        private bool _startWindowClosed;

        /// <param name="buildFailure">Why there is no <paramref name="viewModel"/>. Exactly one of the two is <c>null</c>.</param>
        public async Task RunAsync(
            StartWindowViewModel? viewModel, Exception? buildFailure, bool startedAfterFailedInstall, TimeSpan minimumDuration)
        {
            Task minimum = Task.Delay(minimumDuration);
            StartOutcome outcome = viewModel is null
                ? StartFailed(buildFailure!)
                : await RunSafelyAsync(viewModel, startedAfterFailedInstall);
            await minimum;

            // A close the start window let through ends the app, and never opens the main window: no
            // close may skip the update (owner decision of 2026-12-08 on #1679).
            if (_startWindowClosed)
            {
                return;
            }

            if (outcome.EndsTheApp)
            {
                _desktop.Shutdown();
                return;
            }

            await AskAboutTheLastCrashAsync(viewModel);

            // The player answered by closing the start window, so the app ends as it does above.
            if (_startWindowClosed)
            {
                return;
            }

            HandOver(outcome);
        }

        public StartRun(
            IClassicDesktopStyleApplicationLifetime desktop,
            StartWindow startWindow,
            IServiceProvider appScope,
            CrashRecorder crashRecorder,
            ILogger logger)
        {
            _desktop = desktop;
            _startWindow = startWindow;
            _appScope = appScope;
            _crashRecorder = crashRecorder;
            _logger = logger;
            _startWindow.Closed += (_, _) => _startWindowClosed = true;
        }

        private async Task<StartOutcome> RunSafelyAsync(StartWindowViewModel viewModel, bool startedAfterFailedInstall)
        {
            try
            {
                return await viewModel.RunAsync(startedAfterFailedInstall);
            }
            catch (Exception ex)
            {
                LogStartFailed(_logger, ex);
                return StartFailed(ex);
            }
        }

        /// <summary>
        /// After the update, which may repair the crash, and before the main window, which may be what crashes
        /// (spec 0020). Every way out of the question opens the main window, a fault in it too.
        /// </summary>
        private async Task AskAboutTheLastCrashAsync(StartWindowViewModel? viewModel)
        {
            try
            {
                if (_crashRecorder.Take() is not { } crash)
                {
                    return;
                }

                _crashRecorder.Pause();
                ErrorReportViewModel report = _appScope.GetRequiredService<ErrorReportViewModel>();
                report.OfferCrash(crash);
                viewModel?.ShowCrashQuestion();
                await new ErrorReportWindow { DataContext = report }.ShowDialog(_startWindow);
            }
            catch (Exception ex)
            {
                LogCrashQuestionFailed(_logger, ex);
            }
            finally
            {
                _crashRecorder.Resume();
            }
        }

        /// <summary>
        /// The main window opens before the start window closes: with the default shutdown mode, closing
        /// the last open window ends the app. A Windows shutdown or log-off reaches the lifetime before any
        /// window closes, so the hold of a „Graj” run is wired here (owner decision of 2026-12-06 on #42).
        /// </summary>
        private void HandOver(StartOutcome outcome)
        {
            try
            {
                MainWindowViewModel viewModel = _appScope.GetRequiredService<MainWindowViewModel>();
                viewModel.ShowUpdateStatus(outcome.Reason, outcome.Failure);
                _desktop.ShutdownRequested += (_, e) =>
                {
                    if (viewModel.PatchAndPlay.HoldSessionEnd())
                    {
                        e.Cancel = true;
                    }
                };

                MainWindow mainWindow = new() { DataContext = viewModel };
                _desktop.MainWindow = mainWindow;
                mainWindow.Show();
                _startWindow.Close();
                LogHandedOver(_logger);
            }
            catch (Exception ex)
            {
                // Nothing is left to show, and the update already ran: end the app with the reason in its log.
                LogMainWindowFailed(_logger, ex);
                _crashRecorder.RecordMainWindowFailure(ex);
                _desktop.Shutdown(1);
            }
        }

        private StartOutcome StartFailed(Exception exception)
        {
            string installed = _appScope.GetService<InstalledAppVersion>()?.Value ?? MainWindowViewModel.UnknownValue;
            string reason = StartTexts.CheckFailed(
                Error.Failure(StartWindowViewModel.UnexpectedErrorCode, "The start window failed."), installed);
            return StartOutcome.HandOver(reason, ErrorReportFailures.Update(StartWindowViewModel.UnexpectedErrorCode, exception));
        }
    }
}

using System.ComponentModel;
using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Monads;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.Start;

/// <summary>
/// The start window (spec 0016): the update check, and the update with no question when a newer signed
/// release exists, before anything of the main window is built (owner decision of 2026-12-08 on #1679).
/// Every other ending hands over to the main window with the reason.
/// </summary>
/// <remarks>
/// The handlers run on the thread pool, so hashing a 256 MiB installer never freezes the window. The
/// await comes back on the UI thread, which is where the bound properties change.
/// </remarks>
public sealed partial class StartWindowViewModel : INotifyPropertyChanged
{
    private const string UnexpectedErrorCode = "AppUpdate.Unexpected";

    private readonly IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> _checkHandler;
    private readonly ICommandHandler<InstallAppUpdateCommand, Result> _installHandler;
    private readonly InstalledAppVersion _installedVersion;
    private readonly ILogger<StartWindowViewModel> _logger;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The bar the update's download reports to. The main window shows the same one later.</summary>
    public ProgressBarViewModel Progress { get; }

    public StartPhase Phase { get; private set; } = StartPhase.Checking;

    public string StatusText { get; private set; } = StartTexts.Checking;

    public async Task<StartOutcome> RunAsync(bool startedAfterFailedInstall)
    {
        Progress.SetIndeterminate(true);
        Result<AppUpdateCheckResponse> check = await RunCheckAsync(startedAfterFailedInstall);
        if (check.IsFailure)
        {
            return Finish(StartTexts.CheckFailed(check.Error, _installedVersion.Value));
        }

        return check.Value switch
        {
            { Outcome: AppUpdateCheckOutcome.UpdateAvailable, Update: { } update } => await InstallAsync(update),
            { Outcome: AppUpdateCheckOutcome.CheckFailed, Failure: { } failure } =>
                Finish(StartTexts.CheckFailed(failure, _installedVersion.Value)),
            { Outcome: AppUpdateCheckOutcome.Skipped, SkippedAfter: { } failedAttempt } =>
                Finish(StartTexts.Skipped(failedAttempt, _installedVersion.Value)),
            _ => Finish(null)
        };
    }

    public StartWindowViewModel(
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> checkHandler,
        ICommandHandler<InstallAppUpdateCommand, Result> installHandler,
        InstalledAppVersion installedVersion,
        ProgressBarViewModel progress,
        ILogger<StartWindowViewModel> logger)
    {
        _checkHandler = checkHandler;
        _installHandler = installHandler;
        _installedVersion = installedVersion;
        Progress = progress;
        _logger = logger;
    }

    private async Task<StartOutcome> InstallAsync(AvailableAppUpdate update)
    {
        Enter(StartPhase.Downloading, StartTexts.Downloading(update.Version));

        // Created on the UI thread, so each stage lands there, before the handler's result does.
        Progress<AppUpdateStage> stages = new(stage => OnStage(stage, update.Version));
        Result result = await RunInstallAsync(update, stages);

        // The installer closes the app before it copies, so a success that reaches the app means it
        // ended with the app still running. It starts the new version itself.
        return result.IsSuccess
            ? StartOutcome.EndApp
            : Finish(StartTexts.InstallFailed(result.Error, _installedVersion.Value));
    }

    private void OnStage(AppUpdateStage stage, DesktopVersion version)
    {
        if (Phase == StartPhase.Finished)
        {
            return;
        }

        switch (stage)
        {
            case AppUpdateStage.StartingInstaller:
                Progress.SetIndeterminate(true);
                Enter(StartPhase.StartingInstaller, StartTexts.StartingInstaller);
                break;
            case AppUpdateStage.WaitingForInstaller:
                Enter(StartPhase.WaitingForInstaller, StartTexts.WaitingForInstaller(version));
                break;
        }
    }

    private StartOutcome Finish(string? reason)
    {
        // The main window shows the same bar, which would keep the percent the download reached.
        Progress.Report(new OperationProgress(0, 1));
        Enter(StartPhase.Finished, StatusText);
        return StartOutcome.HandOver(reason);
    }

    /// <summary>
    /// A handler answers with a <see cref="Result"/>, so an exception here is a bug. It is logged, for the
    /// player's bug report, and ends in the main window like a failed check: „Graj” must keep working.
    /// </summary>
    private async Task<Result<AppUpdateCheckResponse>> RunCheckAsync(bool startedAfterFailedInstall)
    {
        try
        {
            return await Task.Run(async () => await _checkHandler.Handle(
                new CheckForAppUpdateQuery(_installedVersion.Value, startedAfterFailedInstall),
                CancellationToken.None));
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            return Result.Failure<AppUpdateCheckResponse>(Unexpected(ex));
        }
    }

    private async Task<Result> RunInstallAsync(AvailableAppUpdate update, IProgress<AppUpdateStage> stages)
    {
        try
        {
            return await Task.Run(async () => await _installHandler.Handle(
                new InstallAppUpdateCommand(update.Version, update.InstallerUri, update.ChecksumUri, stages),
                CancellationToken.None));
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            return Result.Failure(Unexpected(ex));
        }
    }

    private static Error Unexpected(Exception ex) => Error.Failure(UnexpectedErrorCode, ex.Message);

    private void Enter(StartPhase phase, string statusText)
    {
        Phase = phase;
        StatusText = statusText;
        OnPropertyChanged(nameof(Phase));
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    [LoggerMessage(Level = LogLevel.Error, Message = "The desktop app's update check or update threw instead of returning a result")]
    private static partial void LogUnexpectedFailure(ILogger logger, Exception exception);
}

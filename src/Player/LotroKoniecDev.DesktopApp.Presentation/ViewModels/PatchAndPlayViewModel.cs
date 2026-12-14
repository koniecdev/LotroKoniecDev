using System.ComponentModel;
using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The „Graj” button (#42, #1668). A run takes the busy gate, so it never overlaps a save of the settings,
/// and works on the app's own copy of the translation file under <c>data</c>: the download, or the
/// player's own file read as it is, which skips the download (owner decision 3 of 2026-11-18). Then it
/// runs the settled launch flow, which applies the translation when needed and starts the launcher. When
/// Windows protects the game folder, it first asks what the app may change there (#1707).
/// </summary>
/// <remarks>
/// The handlers run on the thread pool, so a patch never freezes the window, and the awaits come back
/// on the UI thread, where the bound properties change. The view model composes the steps itself, as
/// the CLI's commands do (ADR-0033 §3).
/// </remarks>
public sealed partial class PatchAndPlayViewModel : INotifyPropertyChanged
{
    private const string UnexpectedErrorCode = "PatchAndPlay.Unexpected";

    private const string LaunchStep = "launch";

    private const string DownloadStep = "download the translation file";

    private readonly ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>> _syncHandler;
    private readonly ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>> _launchHandler;
    private readonly IQueryHandler<CheckGameFolderAccessQuery, Result<GameFolderAccessResponse>> _checkAccessHandler;
    private readonly ICommandHandler<GrantGameFolderAccessCommand, Result<GameFolderGrantOutcome>> _grantAccessHandler;
    private readonly IDesktopPatchWorkspace _workspace;
    private readonly IGameProcessDetector _processDetector;
    private readonly IWriteAccessChecker _writeAccessChecker;
    private readonly DesktopSettingsStore _store;
    private readonly GameFolderViewModel _gameFolder;
    private readonly OperationGate _gate;
    private readonly ProgressBarViewModel _progress;
    private readonly ISessionEndHold _sessionEndHold;
    private readonly ILogger<PatchAndPlayViewModel> _logger;

    /// <summary>
    /// The last step that failed, with its exception when it threw: the error a step answers with holds neither.
    /// Every path that gives such an error sets it first, so it is never <c>null</c> where a failure is described.
    /// </summary>
    private ErrorReportFailure? _lastStepFailure;

    private bool _isAskingForAccess;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string StatusText { get; private set; } = PatchAndPlayTexts.Ready;

    /// <summary>A „Graj” run is going. A save of the settings holds the gate too, but is not a run.</summary>
    public bool IsRunning { get; private set; }

    public ErrorReportViewModel Report { get; }

    /// <summary>The question about a game folder that Windows protects. Hidden while there is nothing to ask.</summary>
    public GameFolderAccessViewModel Access { get; } = new();

    public DelegateCommand PlayCommand { get; }

    /// <remarks>
    /// The question comes between two runs, never inside one: a run refuses to close and holds a Windows
    /// shutdown, and the player may take any time to answer (#1707).
    /// </remarks>
    public async Task PlayAsync()
    {
        if (!TryBeginRun())
        {
            return;
        }

        GameFolderAccessResponse access = await CheckAccessAsync(_store.Current);
        GameFolderAccessAnswer answer = GameFolderAccessAnswer.NotNow;
        if (access is { State: GameFolderAccessState.ConsentNeeded, Folder: { } folder })
        {
            LeaveRun();
            answer = await AskForAccessAsync(folder);
            if (answer is GameFolderAccessAnswer.Withdrawn || !TryBeginRun())
            {
                ShowStatus(PatchAndPlayTexts.Ready);
                return;
            }
        }

        await FinishRunAsync(access, answer);
    }

    /// <summary>
    /// Closing the last window ends the app, and the end of the app's one scope disposes the game file's
    /// handler, which closes its native handles while the run may still be writing. So a close waits for
    /// the run.
    /// </summary>
    /// <returns><c>true</c> when the close must be cancelled.</returns>
    public bool RefuseClose()
    {
        if (!IsRunning)
        {
            return false;
        }

        ShowStatus(PatchAndPlayTexts.CloseRefused);
        return true;
    }

    /// <summary>
    /// Windows' shutdown or log-off reaches the app's lifetime before any window closes, so the hold
    /// starts here. The status keeps the run's text: the player sees Windows' screen, not a close.
    /// </summary>
    /// <returns><c>true</c> when the session end must be held.</returns>
    public bool HoldSessionEnd()
    {
        if (!IsRunning)
        {
            return false;
        }

        LogSessionEndHeld(_logger);
        return true;
    }

    public PatchAndPlayViewModel(
        ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>> syncHandler,
        ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>> launchHandler,
        IQueryHandler<CheckGameFolderAccessQuery, Result<GameFolderAccessResponse>> checkAccessHandler,
        ICommandHandler<GrantGameFolderAccessCommand, Result<GameFolderGrantOutcome>> grantAccessHandler,
        IDesktopPatchWorkspace workspace,
        IGameProcessDetector processDetector,
        IWriteAccessChecker writeAccessChecker,
        DesktopSettingsStore store,
        GameFolderViewModel gameFolder,
        OperationGate gate,
        ProgressBarViewModel progress,
        ISessionEndHold sessionEndHold,
        ErrorReportViewModel report,
        ILogger<PatchAndPlayViewModel> logger)
    {
        _syncHandler = syncHandler;
        _launchHandler = launchHandler;
        _checkAccessHandler = checkAccessHandler;
        _grantAccessHandler = grantAccessHandler;
        _workspace = workspace;
        _processDetector = processDetector;
        _writeAccessChecker = writeAccessChecker;
        _store = store;
        _gameFolder = gameFolder;
        _gate = gate;
        _progress = progress;
        _sessionEndHold = sessionEndHold;
        Report = report;
        _logger = logger;

        PlayCommand = new DelegateCommand(() => PlayAsync().Forget(_logger), CanStart);
        _gate.PropertyChanged += (_, _) => RefreshCommands();
        _gameFolder.PropertyChanged += (_, _) => RefreshCommands();
        _store.Saved += (_, _) =>
        {
            Access.Withdraw();
            RefreshCommands();
        };
    }

    private async Task FinishRunAsync(GameFolderAccessResponse access, GameFolderAccessAnswer answer)
    {
        try
        {
            _sessionEndHold.Begin(PatchAndPlayTexts.SessionEndReason);
            DesktopSettings settings = _store.Current;
            if (DatFilePathIn(settings) is not { } datFilePath)
            {
                EndWithFailure(PatchAndPlayTexts.GameFileMissing);
                return;
            }

            if (await GameRunningTextAsync() is { } gameRunningText)
            {
                EndWithFailure(gameRunningText);
                return;
            }

            MissingAccess? missingAccess = await SettleAccessAsync(datFilePath, access, answer);
            DesktopPatchFiles files = _workspace.FilesFor(datFilePath);
            ShowStatus(PatchAndPlayTexts.Launching);
            PreparedTranslationFile prepared = await PrepareTranslationFileAsync(settings, files);
            if (prepared.FailureText is { } failureText)
            {
                EndWithFailure(failureText);
                return;
            }

            Result<GameLaunchingResponse> result = await RunAsync(
                LaunchStep,
                () => _launchHandler.Handle(
                    new GameLaunchingCommand(datFilePath, files.GameVersionFilePath, files.WorkingTranslationFilePath, _progress),
                    CancellationToken.None));
            if (result.IsFailure)
            {
                bool isAccessTheCause = result.Error.Code == DomainErrors.GameLaunch.RepatchFailedCode
                    && await IsStillMissingAsync(missingAccess, datFilePath);
                EndWithFailure(isAccessTheCause
                    ? DescribeMissingAccess(missingAccess!.Text, missingAccess)
                    : DescribeFailure(result.Error));
                return;
            }

            bool isRepairStopped = result.Value.RepairFailure is not null && await IsStillMissingAsync(missingAccess, datFilePath);
            EndWithSuccess(PatchAndPlayTexts.WithEarlierDownloadNote(
                isRepairStopped
                    ? DescribeMissingAccess(GameFolderAccessTexts.RepairNotPossible, missingAccess!)
                    : DescribeLaunch(result.Value),
                prepared.UsedEarlierDownload));
        }
        catch (Exception ex)
        {
            // The steps answer with Results, so this is a bug in the run's own code (#1672).
            LogRunFailed(_logger, ex);
            EndWithFailure(DescribeFailure(Unexpected("run", ex)));
        }
        finally
        {
            EndRun();
        }
    }

    /// <summary>
    /// A running game is the run's own message, and its file answers nothing about the rights. A check that
    /// fails never stops „Graj”: the patch then says itself what is wrong.
    /// </summary>
    private async Task<GameFolderAccessResponse> CheckAccessAsync(DesktopSettings settings)
    {
        Result<GameFolderAccessResponse> access = await RunAsync(
            "check the rights to the game folder",
            () => DatFilePathIn(settings) is { } datFilePath && !_processDetector.IsLotroRunning()
                ? _checkAccessHandler.Handle(new CheckGameFolderAccessQuery(datFilePath), CancellationToken.None)
                : new ValueTask<Result<GameFolderAccessResponse>>(Result.Success(GameFolderAccessResponse.NotNeeded)));
        return access.IsSuccess ? access.Value : GameFolderAccessResponse.NotNeeded;
    }

    private async Task<GameFolderAccessAnswer> AskForAccessAsync(string folder)
    {
        _isAskingForAccess = true;
        RefreshCommands();
        ShowStatus(GameFolderAccessTexts.Waiting);
        try
        {
            return await Access.AskAsync(folder);
        }
        finally
        {
            _isAskingForAccess = false;
            RefreshCommands();
        }
    }

    /// <summary>
    /// Carries out the player's answer. Without the rights the run still goes on, because the launcher can
    /// start when the translation needs no write (#1707).
    /// </summary>
    /// <returns>Why the rights are missing, or <c>null</c> when the app has them or never had to ask.</returns>
    private async Task<MissingAccess?> SettleAccessAsync(
        string datFilePath, GameFolderAccessResponse access, GameFolderAccessAnswer answer)
    {
        if (access.Folder is not { } folder)
        {
            return null;
        }

        if (access.State is GameFolderAccessState.Refused)
        {
            return new MissingAccess(GameFolderAccessTexts.Refused(folder), null);
        }

        if (answer is GameFolderAccessAnswer.NotNow)
        {
            return new MissingAccess(GameFolderAccessTexts.Declined, null);
        }

        GameFolderGrantScope scope = answer is GameFolderAccessAnswer.WholeFolder
            ? GameFolderGrantScope.WholeFolder
            : GameFolderGrantScope.GameFileOnly;
        Result<GameFolderGrantOutcome> granted = await RunAsync(
            "give the rights to the game folder",
            () => _grantAccessHandler.Handle(
                new GrantGameFolderAccessCommand(datFilePath, folder, scope), CancellationToken.None));

        return granted switch
        {
            { IsFailure: true } => new MissingAccess(GameFolderAccessTexts.GrantFailed(folder), _lastStepFailure),
            { Value: GameFolderGrantOutcome.PromptDeclined } => new MissingAccess(GameFolderAccessTexts.Declined, null),
            _ => null
        };
    }

    /// <summary>
    /// The patch hides why it failed, so a new write check tells the missing rights from any other cause. Not
    /// the check before the run: the launcher this run started counts as a running game, and it can hold the
    /// game file.
    /// </summary>
    private async Task<bool> IsStillMissingAsync(MissingAccess? missingAccess, string datFilePath) =>
        missingAccess is not null
        && (await Task.Run(() => _writeAccessChecker.CheckFile(datFilePath))).Refusal is DatFileWriteRefusal.AccessDenied;

    private string DescribeMissingAccess(string text, MissingAccess missingAccess) =>
        missingAccess.Failure is { } failure ? WithReport(text, failure) : text;

    /// <summary>
    /// A download that fails falls back to the last download (spec 0001 Q5), never to the working copy:
    /// that copy may hold an override the player has cleared.
    /// </summary>
    private async Task<PreparedTranslationFile> PrepareTranslationFileAsync(DesktopSettings settings, DesktopPatchFiles files)
    {
        bool usedEarlierDownload = false;
        if (settings.TranslationFileOverride is { } overridePath)
        {
            Result copied = await RunAsync("copy the player's translation file", () => _workspace.UseTranslationFile(overridePath, files));
            if (copied.IsFailure)
            {
                return PreparedTranslationFile.Failed(copied.Error.Code switch
                {
                    DomainErrors.DesktopPatchWorkspace.SourceNotFoundCode => PatchAndPlayTexts.OverrideMissing(overridePath),
                    DomainErrors.DesktopPatchWorkspace.SourceUnreadableCode =>
                        WithReport(PatchAndPlayTexts.OverrideUnreadable(overridePath), _lastStepFailure!),
                    _ => DescribeFailure(copied.Error)
                });
            }
        }
        else
        {
            string downloadPath = _workspace.DownloadedTranslationFilePath;
            Result<TranslationFileSyncResponse> synced = await RunAsync(
                DownloadStep,
                () => _syncHandler.Handle(new SyncTranslationFileCommand(TmsConstants.DefaultBaseUrl, downloadPath), CancellationToken.None));
            if (synced.IsFailure)
            {
                return PreparedTranslationFile.Failed(DescribeFailure(synced.Error));
            }

            LogSyncOutcome(_logger, synced.Value.Outcome, synced.Value.Detail ?? string.Empty);

            Result copied = await RunAsync("copy the downloaded translation file", () => _workspace.UseTranslationFile(downloadPath, files));
            if (copied.IsFailure)
            {
                return PreparedTranslationFile.Failed((copied.Error.Code, synced.Value.Outcome) switch
                {
                    (not DomainErrors.DesktopPatchWorkspace.SourceNotFoundCode, _) => DescribeFailure(copied.Error),
                    (_, TranslationFileSyncOutcome.UpToDate) => PatchAndPlayTexts.DownloadMissing(downloadPath),
                    (_, TranslationFileSyncOutcome.Updated) => WithReport(PatchAndPlayTexts.WorkspaceFailed, _lastStepFailure!),
                    (_, TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache) => WithReport(
                        PatchAndPlayTexts.DownloadRefused,
                        new ErrorReportFailure(DownloadStep, "PatchAndPlay.DownloadRefused", synced.Value.Detail ?? string.Empty)),
                    _ => PatchAndPlayTexts.NoDownloadYet
                });
            }

            usedEarlierDownload = synced.Value.Outcome is TranslationFileSyncOutcome.OfflineUsedCache
                or TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache
                or TranslationFileSyncOutcome.EndpointUnresolvedUsedCache;
        }

        return new PreparedTranslationFile(null, usedEarlierDownload);
    }

    /// <summary>
    /// Checked before the download and the copy, so a running game costs no work. The patch step checks
    /// again, because the game may start in between.
    /// </summary>
    private async Task<string?> GameRunningTextAsync()
    {
        Result notRunning = await RunAsync("check that the game is not running", EnsureGameNotRunning);
        return notRunning.IsFailure ? DescribeFailure(notRunning.Error) : null;
    }

    private Result EnsureGameNotRunning() =>
        _processDetector.IsLotroRunning()
            ? Result.Failure(DomainErrors.GameLaunch.GameAlreadyRunning)
            : Result.Success();

    /// <summary>
    /// A handler or port answers with a <see cref="Result"/>, so an exception here is a bug. It is
    /// logged for the player's bug report and shown as a failure, and the app keeps running.
    /// </summary>
    private async Task<Result<T>> RunAsync<T>(string step, Func<ValueTask<Result<T>>> work)
    {
        Result<T> result;
        try
        {
            result = await Task.Run(async () => await work());
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, step, ex);
            return Result.Failure<T>(Unexpected(step, ex));
        }

        if (result.IsFailure)
        {
            _lastStepFailure = ErrorReportFailures.From(step, result.Error);
            LogStepFailed(_logger, step, result.Error.Code, result.Error.Message);
        }

        return result;
    }

    private async Task<Result> RunAsync(string step, Func<Result> work)
    {
        Result result;
        try
        {
            result = await Task.Run(work);
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, step, ex);
            return Result.Failure(Unexpected(step, ex));
        }

        if (result.IsFailure)
        {
            _lastStepFailure = ErrorReportFailures.From(step, result.Error);
            LogStepFailed(_logger, step, result.Error.Code, result.Error.Message);
        }

        return result;
    }

    private Error Unexpected(string step, Exception ex)
    {
        _lastStepFailure = ErrorReportFailures.From(step, UnexpectedErrorCode, ex);
        return Error.Failure(UnexpectedErrorCode, ex.Message);
    }

    private string DescribeFailure(Error error)
    {
        (string text, bool isReportable) = PatchAndPlayTexts.ForError(error);
        return isReportable ? WithReport(text, _lastStepFailure!) : text;
    }

    private string DescribeLaunch(GameLaunchingResponse response) => response switch
    {
        { RepairFailure: { } reason } => WithReport(
            PatchAndPlayTexts.LauncherStartedRepairFailed,
            new ErrorReportFailure(LaunchStep, "PatchAndPlay.RepairFailed", reason)),
        { TranslationsApplied: true, AppliedCount: 0 } => WithReport(
            PatchAndPlayTexts.LauncherStartedNothingApplied,
            new ErrorReportFailure(LaunchStep, "PatchAndPlay.NothingApplied", response.ToString())),
        { TranslationsApplied: true } => PatchAndPlayTexts.PatchedAndLauncherStarted,
        _ => PatchAndPlayTexts.LauncherStarted
    };

    /// <summary>The one place that names the log file, so the sentence and the report always come together.</summary>
    private string WithReport(string text, ErrorReportFailure failure)
    {
        Report.Offer(failure);
        return $"{text} {PatchAndPlayTexts.LogHint}";
    }

    private string? DatFilePathIn(DesktopSettings settings) =>
        settings.GameFolder is { } folder && _store.ContainsGame(folder)
            ? Path.Combine(folder, DatFileConstants.DatFileName)
            : null;

    private bool CanStart() =>
        !IsRunning
        && !_isAskingForAccess
        && !_gate.IsBusy
        && !_gameFolder.IsPanelVisible
        && _store.Current.GameFolder is not null;

    /// <summary>The bar starts at 0 with no percent: the first steps send no reports.</summary>
    private bool TryBeginRun()
    {
        if (!CanStart() || !_gate.TryEnter())
        {
            return false;
        }

        SetRunning(true);
        Report.Clear();
        _progress.Report(new OperationProgress(0, 1));
        _progress.SetIndeterminate(true);
        return true;
    }

    /// <summary>A failed run leaves the bar at 0, so no percent sits next to the failure text.</summary>
    private void EndWithFailure(string text)
    {
        _progress.Report(new OperationProgress(0, 1));
        ShowStatus(text);
    }

    /// <summary>The patcher sends no final report, so the bar is set to 100 here (#41 review note 1).</summary>
    private void EndWithSuccess(string text)
    {
        _progress.Report(new OperationProgress(1, 1));
        ShowStatus(text);
    }

    private void EndRun()
    {
        LeaveRun();
        _sessionEndHold.End();
    }

    private void LeaveRun()
    {
        _progress.SetIndeterminate(false);
        _gate.Exit();
        SetRunning(false);
    }

    private void SetRunning(bool isRunning)
    {
        IsRunning = isRunning;
        OnPropertyChanged(nameof(IsRunning));
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        PlayCommand.RaiseCanExecuteChanged();
    }

    private void ShowStatus(string text)
    {
        StatusText = text;
        OnPropertyChanged(nameof(StatusText));
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    [LoggerMessage(Level = LogLevel.Information, Message = "Translation file sync: {Outcome} {Detail}")]
    private static partial void LogSyncOutcome(ILogger logger, TranslationFileSyncOutcome outcome, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The desktop app's step '{Step}' failed: {Code} {Message}")]
    private static partial void LogStepFailed(ILogger logger, string step, string code, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "The desktop app's step '{Step}' threw instead of returning a result")]
    private static partial void LogUnexpectedFailure(ILogger logger, string step, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The desktop app's „Graj” run threw outside its steps")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Windows asked to end the session during a run; the app holds it until the run ends")]
    private static partial void LogSessionEndHeld(ILogger logger);

    /// <param name="Failure">The failed grant, which the player can report. A choice of theirs is not a failure.</param>
    private sealed record MissingAccess(string Text, ErrorReportFailure? Failure);

    /// <param name="FailureText">The Polish text to show when the step failed, or <c>null</c> when the working copy is ready.</param>
    private sealed record PreparedTranslationFile(string? FailureText, bool UsedEarlierDownload)
    {
        public static PreparedTranslationFile Failed(string failureText) => new(failureText, false);
    }
}

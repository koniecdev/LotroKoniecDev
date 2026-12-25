using System.ComponentModel;
using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.CleanStart;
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
/// Windows protects the game folder, it first asks what the app may change there (#1707). With „Spolszczenie”
/// off, or after „Napraw teksty”, it gives the game a clean English text file first and starts only the launcher
/// (spec 0022).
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

    /// <summary>After this long the status says what the app waits for (owner decision of 2026-12-23 on #1381).</summary>
    private static readonly TimeSpan SlowDownloadDelay = TimeSpan.FromSeconds(5);

    private readonly ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>> _syncHandler;
    private readonly ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>> _launchHandler;
    private readonly IQueryHandler<CheckGameFolderAccessQuery, Result<GameFolderAccessResponse>> _checkAccessHandler;
    private readonly ICommandHandler<GrantGameFolderAccessCommand, Result<GameFolderGrantOutcome>> _grantAccessHandler;
    private readonly ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>> _settleHandler;
    private readonly ICommandHandler<StartLauncherCommand, Result> _startLauncherHandler;
    private readonly IDesktopPatchWorkspace _workspace;
    private readonly ICleanStartFiles _cleanStartFiles;
    private readonly IGameProcessDetector _processDetector;
    private readonly IWriteAccessChecker _writeAccessChecker;
    private readonly DesktopSettingsStore _store;
    private readonly GameFolderViewModel _gameFolder;
    private readonly OperationGate _gate;
    private readonly ProgressBarViewModel _progress;
    private readonly ISessionEndHold _sessionEndHold;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PatchAndPlayViewModel> _logger;

    /// <summary>
    /// The last step that failed, with its exception when it threw: the error a step answers with holds neither.
    /// Every path that gives such an error sets it first, so it is never <c>null</c> where a failure is described.
    /// </summary>
    private ErrorReportFailure? _lastStepFailure;

    private bool _isAskingForAccess;

    /// <summary>
    /// Set only while the download step goes, and only on the UI thread. A close then cancels it, and the run
    /// itself clears it.
    /// </summary>
    private CancellationTokenSource? _download;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string StatusText { get; private set; } = PatchAndPlayTexts.Ready;

    /// <summary>A „Graj” run is going. A save of the settings holds the gate too, but is not a run.</summary>
    public bool IsRunning { get; private set; }

    public string TranslationOffNote { get; } = PatchAndPlayTexts.TranslationOff;

    public bool IsTranslationOff => !_store.Current.TranslationEnabled;

    public ErrorReportViewModel Report { get; }

    /// <summary>The question about a game folder that Windows protects. Hidden while there is nothing to ask.</summary>
    public GameFolderAccessViewModel Access { get; } = new();

    public DelegateCommand PlayCommand { get; }

    /// <remarks>
    /// The question comes between two runs, never inside one: outside its download a run refuses to close and
    /// holds a Windows shutdown, and the player may take any time to answer (#1707).
    /// </remarks>
    public async Task PlayAsync()
    {
        if (!TryBeginRun())
        {
            return;
        }

        AccessCheck check = await CheckAccessAsync(_store.Current);
        GameFolderAccessAnswer answer = GameFolderAccessAnswer.NotNow;
        if (check.Response is { State: GameFolderAccessState.ConsentNeeded, Folder: { } folder })
        {
            LeaveRun();
            answer = await AskForAccessAsync(folder, check.Need is GameFolderAccessNeed.GameFile);
            if (answer is GameFolderAccessAnswer.Withdrawn || !TryBeginRun())
            {
                ShowStatus(PatchAndPlayTexts.Ready);
                return;
            }
        }

        await FinishRunAsync(check, answer);
    }

    /// <summary>
    /// Closing the last window ends the app, and the end of the app's one scope disposes the game file's
    /// handler, which closes its native handles while the run may still be writing. So a close waits for
    /// the run. Only the download lets it pass, because no game file is open then: it can take minutes, and
    /// the close stops it (owner decision of 2026-12-23 on #1381).
    /// </summary>
    /// <returns><c>true</c> when the close must be cancelled.</returns>
    public bool RefuseClose()
    {
        if (_download is { } download)
        {
            // The field stays set: the close of the last window asks HoldSessionEnd next, and a "yes" there
            // would leave the app running with no window.
            LogDownloadStopped(_logger);
            download.Cancel();
            return false;
        }

        if (!IsRunning)
        {
            return false;
        }

        ShowStatus(PatchAndPlayTexts.CloseRefused);
        return true;
    }

    /// <summary>
    /// Windows' shutdown or log-off reaches the app's lifetime before any window closes, so the hold
    /// starts here. The status keeps the run's text: the player sees Windows' screen, not a close. A
    /// download holds nothing, as in <see cref="RefuseClose"/>.
    /// </summary>
    /// <returns><c>true</c> when the session end must be held.</returns>
    public bool HoldSessionEnd()
    {
        if (!IsRunning || _download is not null)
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
        ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>> settleHandler,
        ICommandHandler<StartLauncherCommand, Result> startLauncherHandler,
        IDesktopPatchWorkspace workspace,
        ICleanStartFiles cleanStartFiles,
        IGameProcessDetector processDetector,
        IWriteAccessChecker writeAccessChecker,
        DesktopSettingsStore store,
        GameFolderViewModel gameFolder,
        CleanStartRequests cleanStartRequests,
        OperationGate gate,
        ProgressBarViewModel progress,
        ISessionEndHold sessionEndHold,
        ErrorReportViewModel report,
        TimeProvider timeProvider,
        ILogger<PatchAndPlayViewModel> logger)
    {
        _syncHandler = syncHandler;
        _launchHandler = launchHandler;
        _checkAccessHandler = checkAccessHandler;
        _grantAccessHandler = grantAccessHandler;
        _settleHandler = settleHandler;
        _startLauncherHandler = startLauncherHandler;
        _workspace = workspace;
        _cleanStartFiles = cleanStartFiles;
        _processDetector = processDetector;
        _writeAccessChecker = writeAccessChecker;
        _store = store;
        _gameFolder = gameFolder;
        _gate = gate;
        _progress = progress;
        _sessionEndHold = sessionEndHold;
        Report = report;
        _timeProvider = timeProvider;
        _logger = logger;

        PlayCommand = new DelegateCommand(() => PlayAsync().Forget(_logger), CanStart);
        _gate.PropertyChanged += (_, _) => RefreshCommands();
        _gameFolder.PropertyChanged += (_, _) => RefreshCommands();
        _store.Saved += (_, _) =>
        {
            Access.Withdraw();
            RefreshCommands();
            OnPropertyChanged(nameof(IsTranslationOff));
        };
        // The main window reads the switch before the first-run panel loads the settings.
        _store.Loaded += (_, _) => OnPropertyChanged(nameof(IsTranslationOff));
        cleanStartRequests.Changed += (_, _) =>
        {
            Access.Withdraw();
            RefreshCommands();
        };
    }

    private async Task FinishRunAsync(AccessCheck check, GameFolderAccessAnswer answer)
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

            MissingAccess? missingAccess = await SettleAccessAsync(datFilePath, check.Response, answer);

            // The player may have started the game while Windows asked, and a clean start renames its file.
            if (check.Response.State is GameFolderAccessState.ConsentNeeded && await GameRunningTextAsync() is { } startedMeanwhile)
            {
                EndWithFailure(startedMeanwhile);
                return;
            }

            DesktopPatchFiles files = _workspace.FilesFor(datFilePath);
            ShowStatus(PatchAndPlayTexts.Launching);
            List<string> notes = [];
            if (!await RunCleanStartAsync(datFilePath, files, settings, check, missingAccess, notes))
            {
                return;
            }

            if (!settings.TranslationEnabled)
            {
                await StartLauncherOnlyAsync(datFilePath, PatchAndPlayTexts.LauncherStartedTranslationOff, notes);
                return;
            }

            if (await PrepareTranslationFileAsync(settings, files) is not { } prepared)
            {
                return;
            }

            if (prepared.FailureText is { } failureText)
            {
                EndWithFailure(Joined(failureText, notes));
                return;
            }

            // The download can take minutes, and the launch step sees a running game only after the mark below is gone.
            if (await GameRunningTextAsync() is { } startedDuringTheDownload)
            {
                EndWithFailure(Joined(startedDuringTheDownload, notes));
                return;
            }

            // Right before the patch: a run that stops half way must not leave the file marked as clean English, and a
            // run that fails before it keeps the mark, so a later switch-off needs no second download.
            Result forgotten = await RunAsync("forget the clean game file", () => _cleanStartFiles.ForgetCleanGameFile(files));
            if (forgotten.IsFailure)
            {
                EndWithFailure(Joined(WithReport(PatchAndPlayTexts.WorkspaceFailed, _lastStepFailure!), notes));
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
                EndWithFailure(Joined(
                    isAccessTheCause
                        ? DescribeMissingAccess(missingAccess!.Text, missingAccess)
                        : DescribeFailure(result.Error),
                    notes));
                return;
            }

            // While a repair already waits, the settings show no „Napraw teksty”, and the note of the clean start that
            // did not happen says what to do.
            if (result.Value.IsGameFileDamaged && !await IsSetAsideDueAsync(datFilePath, settings))
            {
                notes.Add(PatchAndPlayTexts.GameFileDamaged);
            }

            bool isRepairStopped = result.Value.RepairFailure is not null && await IsStillMissingAsync(missingAccess, datFilePath);
            EndWithSuccess(Joined(
                PatchAndPlayTexts.WithEarlierDownloadNote(
                    isRepairStopped
                        ? DescribeMissingAccess(GameFolderAccessTexts.RepairNotPossible, missingAccess!)
                        : DescribeLaunch(result.Value),
                    prepared.UsedEarlierDownload),
                notes));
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
    /// Spec 0022, R4 and R5: first settles a game file an earlier run set aside, then sets the game file aside
    /// when a clean start is due. A run that put the old file back moves nothing again (owner decision of
    /// 2026-12-14). The app never patches while a file set aside exists.
    /// </summary>
    /// <param name="notes">Gets what the player must know about a clean start that did not happen.</param>
    /// <returns><c>false</c> when the run has ended, with only the launcher started or a failure shown.</returns>
    private async Task<bool> RunCleanStartAsync(
        string datFilePath, DesktopPatchFiles files, DesktopSettings settings, AccessCheck check, MissingAccess? missingAccess, List<string> notes)
    {
        Result<CleanStartSettlement> settled = await RunAsync(
            "settle the clean start",
            () => _settleHandler.Handle(new SettleCleanStartCommand(datFilePath, files), CancellationToken.None));
        if (settled.IsFailure)
        {
            EndWithFailure(WithReport(PatchAndPlayTexts.CleanStartSettleFailed, _lastStepFailure!));
            return false;
        }

        if (settled.Value is CleanStartSettlement.NotFinished or CleanStartSettlement.SettledOldFileKept)
        {
            await StartLauncherOnlyAsync(
                datFilePath,
                settled.Value is CleanStartSettlement.NotFinished
                    ? PatchAndPlayTexts.CleanStartNotFinished
                    : PatchAndPlayTexts.CleanStartOldFileKept,
                notes);
            return false;
        }

        if (settled.Value is CleanStartSettlement.PutBack)
        {
            notes.Add(PatchAndPlayTexts.CleanStartFailed(await IsSetAsideDueAsync(datFilePath, settings)));
            return true;
        }

        if (!await IsSetAsideDueAsync(datFilePath, settings))
        {
            return true;
        }

        if (await SetAsideAsync(datFilePath, files, settings, check, missingAccess) is { } stayed)
        {
            notes.Add(stayed);
            return true;
        }

        await StartLauncherOnlyAsync(
            datFilePath,
            settings.TranslationEnabled ? PatchAndPlayTexts.RepairStarted : PatchAndPlayTexts.TranslationTurnedOff,
            notes);
        return false;
    }

    /// <summary>
    /// A "no" of the player moves nothing. Any other missing right is tried anyway: a folder the app may not ask
    /// about can still let the player write, and a refused move says the same as the question would.
    /// </summary>
    /// <returns>Why the game file stayed, or <c>null</c> when it is set aside.</returns>
    private async Task<string?> SetAsideAsync(
        string datFilePath, DesktopPatchFiles files, DesktopSettings settings, AccessCheck check, MissingAccess? missingAccess)
    {
        string needsWholeFolder = PatchAndPlayTexts.CleanStartNeedsWholeFolder(settings.TranslationEnabled);
        if (missingAccess is { IsPlayersChoice: true })
        {
            return needsWholeFolder;
        }

        // The mark belongs to the file in place: next to a file set aside it would mean a settle already kept the new one.
        Result forgotten = await RunAsync("forget the clean game file", () => _cleanStartFiles.ForgetCleanGameFile(files));
        if (forgotten.IsFailure)
        {
            return WithReport(PatchAndPlayTexts.SetAsideFailed(settings.TranslationEnabled), _lastStepFailure!);
        }

        Result setAside = await RunAsync("set the game file aside", () => _cleanStartFiles.SetAside(datFilePath));
        if (setAside.IsSuccess)
        {
            return null;
        }

        if (setAside.Error.Code != DomainErrors.CleanStart.AccessDeniedCode)
        {
            return WithReport(PatchAndPlayTexts.SetAsideFailed(settings.TranslationEnabled), _lastStepFailure!);
        }

        // Only a grant that failed leads back to the question; with nothing to ask, the folder itself is the cause.
        return missingAccess is { Failure: not null }
            ? DescribeMissingAccess(needsWholeFolder, missingAccess)
            : PatchAndPlayTexts.CleanStartFolderRefused(
                check.Response.Folder ?? Path.GetDirectoryName(datFilePath) ?? datFilePath, settings.TranslationEnabled);
    }

    /// <summary>From the game folder: a clean start may have just renamed the game file.</summary>
    private async Task StartLauncherOnlyAsync(string datFilePath, string text, List<string> notes)
    {
        string gameFolder = Path.GetDirectoryName(datFilePath) ?? datFilePath;
        Result started = await RunAsync(
            LaunchStep,
            () => _startLauncherHandler.Handle(new StartLauncherCommand(gameFolder), CancellationToken.None));
        if (started.IsFailure)
        {
            EndWithFailure(Joined(DescribeFailure(started.Error), notes));
            return;
        }

        EndWithSuccess(Joined(text, notes));
    }

    private Task<bool> IsSetAsideDueAsync(string datFilePath, DesktopSettings settings) =>
        Task.Run(() => IsSetAsideDue(datFilePath, settings));

    /// <summary>
    /// P1 of spec 0022. Off means English for every game the app points at (owner decision 3 of 2026-12-15), so a
    /// game file counts as Polish until a clean start marked it.
    /// </summary>
    private bool IsSetAsideDue(string datFilePath, DesktopSettings settings)
    {
        // Only the launcher makes the new file, so a folder without it keeps its game file in place.
        CleanStartFileState state = _cleanStartFiles.Inspect(datFilePath);
        if (state.HasSetAside || !state.HasGameFile || !state.HasLauncher)
        {
            return false;
        }

        CleanStartMarks marks = _cleanStartFiles.ReadMarks(_workspace.FilesFor(datFilePath));
        return settings.TranslationEnabled ? marks.IsRequested : !marks.IsClean;
    }

    /// <summary>
    /// A running game is the run's own message, and its file answers nothing about the rights. A check that
    /// fails never stops „Graj”: the patch or the move then says itself what is wrong. A run that writes nothing
    /// into the game folder asks nothing.
    /// </summary>
    private async Task<AccessCheck> CheckAccessAsync(DesktopSettings settings)
    {
        Result<AccessCheck> check = await RunAsync("check the rights to the game folder", () => CheckAccess(settings));
        return check.IsSuccess ? check.Value : AccessCheck.Nothing;
    }

    private async ValueTask<Result<AccessCheck>> CheckAccess(DesktopSettings settings)
    {
        if (DatFilePathIn(settings) is not { } datFilePath || _processDetector.IsLotroRunning())
        {
            return Result.Success(AccessCheck.Nothing);
        }

        GameFolderAccessNeed need = IsSetAsideDue(datFilePath, settings) ? GameFolderAccessNeed.WholeFolder : GameFolderAccessNeed.GameFile;
        if (need is GameFolderAccessNeed.GameFile && !settings.TranslationEnabled)
        {
            return Result.Success(AccessCheck.Nothing);
        }

        Result<GameFolderAccessResponse> access = await _checkAccessHandler.Handle(
            new CheckGameFolderAccessQuery(datFilePath, need), CancellationToken.None);
        return access.IsSuccess
            ? Result.Success(new AccessCheck(access.Value, need))
            : Result.Failure<AccessCheck>(access.Error);
    }

    private async Task<GameFolderAccessAnswer> AskForAccessAsync(string folder, bool offersGameFileOnly)
    {
        _isAskingForAccess = true;
        RefreshCommands();
        ShowStatus(GameFolderAccessTexts.Waiting);
        try
        {
            return await Access.AskAsync(folder, offersGameFileOnly);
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
            return new MissingAccess(GameFolderAccessTexts.Refused(folder), null, IsPlayersChoice: false);
        }

        if (answer is GameFolderAccessAnswer.NotNow)
        {
            return new MissingAccess(GameFolderAccessTexts.Declined, null, IsPlayersChoice: true);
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
            { IsFailure: true } => new MissingAccess(GameFolderAccessTexts.GrantFailed(folder), _lastStepFailure, IsPlayersChoice: false),
            { Value: GameFolderGrantOutcome.PromptDeclined } => new MissingAccess(GameFolderAccessTexts.Declined, null, IsPlayersChoice: true),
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
    /// <returns><c>null</c> when the app is closing, so the run ends with nothing more to do or show.</returns>
    private async Task<PreparedTranslationFile?> PrepareTranslationFileAsync(DesktopSettings settings, DesktopPatchFiles files)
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
            if (await DownloadAsync(downloadPath) is not { } synced)
            {
                return null;
            }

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
                    (_, TranslationFileSyncOutcome.ResponseTooLargeUsedCache) => WithReport(
                        PatchAndPlayTexts.DownloadTooLarge,
                        new ErrorReportFailure(DownloadStep, "PatchAndPlay.DownloadTooLarge", synced.Value.Detail ?? string.Empty)),
                    _ => PatchAndPlayTexts.NoDownloadYet
                });
            }

            usedEarlierDownload = synced.Value.Outcome is TranslationFileSyncOutcome.OfflineUsedCache
                or TranslationFileSyncOutcome.IntegrityCheckFailedUsedCache
                or TranslationFileSyncOutcome.ResponseTooLargeUsedCache
                or TranslationFileSyncOutcome.EndpointUnresolvedUsedCache;
        }

        return new PreparedTranslationFile(null, usedEarlierDownload);
    }

    /// <summary>
    /// The one step a close may end (#1381). The end checks the cancel whatever the sync answered: a close
    /// that comes after the last byte still ends the run before it touches the game.
    /// </summary>
    /// <returns><c>null</c> when a close stopped the download.</returns>
    private async Task<Result<TranslationFileSyncResponse>?> DownloadAsync(string downloadPath)
    {
        using CancellationTokenSource download = new();
        _download = download;
        _sessionEndHold.End();
        try
        {
            // A close refused in an earlier step left its own text, which is not true from here on.
            ShowStatus(PatchAndPlayTexts.Launching);
            Task<Result<TranslationFileSyncResponse>> sync = RunAsync(
                DownloadStep,
                () => _syncHandler.Handle(new SyncTranslationFileCommand(TmsConstants.DefaultBaseUrl, downloadPath), download.Token),
                download.Token);
            if (await Task.WhenAny(sync, Task.Delay(SlowDownloadDelay, _timeProvider)) != sync)
            {
                ShowStatus(PatchAndPlayTexts.WaitingForDownload);
            }

            Result<TranslationFileSyncResponse> synced = await sync;
            if (download.IsCancellationRequested)
            {
                return null;
            }

            _sessionEndHold.Begin(PatchAndPlayTexts.SessionEndReason);
            ShowStatus(PatchAndPlayTexts.Launching);
            return synced;
        }
        catch (OperationCanceledException) when (download.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _download = null;
        }
    }

    /// <summary>
    /// Checked before the download and the copy, so a running game costs no work, and again after them. The
    /// patch step checks too, because the game may start in between.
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
    /// <param name="cancellationToken">A cancel of this token is no bug: it leaves as it is.</param>
    private async Task<Result<T>> RunAsync<T>(
        string step, Func<ValueTask<Result<T>>> work, CancellationToken cancellationToken = default)
    {
        Result<T> result;
        try
        {
            result = await Task.Run(async () => await work());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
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

    private async Task<Result> RunAsync(string step, Func<ValueTask<Result>> work)
    {
        Result result;
        try
        {
            result = await Task.Run(async () => await work());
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

    private static string Joined(string text, List<string> notes) =>
        notes.Count == 0 ? text : string.Join(" ", notes.Prepend(text));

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

    [LoggerMessage(Level = LogLevel.Information, Message = "The window closed during the download, so the app stops it and ends")]
    private static partial void LogDownloadStopped(ILogger logger);

    /// <param name="Failure">The failed grant, which the player can report. A choice of theirs is not a failure.</param>
    /// <param name="IsPlayersChoice">„Nie teraz” or a "No" at the Windows prompt: a clean start then moves nothing.</param>
    private sealed record MissingAccess(string Text, ErrorReportFailure? Failure, bool IsPlayersChoice);

    /// <param name="Need">What the question was about, so its answer is read for the same change.</param>
    private sealed record AccessCheck(GameFolderAccessResponse Response, GameFolderAccessNeed Need)
    {
        public static AccessCheck Nothing { get; } = new(GameFolderAccessResponse.NotNeeded, GameFolderAccessNeed.GameFile);
    }

    /// <param name="FailureText">The Polish text to show when the step failed, or <c>null</c> when the working copy is ready.</param>
    private sealed record PreparedTranslationFile(string? FailureText, bool UsedEarlierDownload)
    {
        public static PreparedTranslationFile Failed(string failureText) => new(failureText, false);
    }
}

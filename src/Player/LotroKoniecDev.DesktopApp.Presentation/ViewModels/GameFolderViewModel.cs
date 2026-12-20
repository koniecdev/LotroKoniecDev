using System.ComponentModel;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The game-folder panel (#43). It finds the game when no usable folder is saved, at start and again
/// whenever the player asks (#1729), and it asks the player about every folder from a source outside the
/// allow-list (ADR-0069 §2, the #1292 ruling). Only one known install found on a first run is saved with
/// no question. A saved folder that lost its game file is replaced only after the player says so.
/// </summary>
/// <remarks>
/// The disk scan cannot be cancelled, so its result is dropped once the player opens the folder picker
/// or the settings window: a late result must never choose for a player who is already choosing. A
/// search the player starts while a dropped scan still runs waits for that scan and uses its result, so
/// two scans never read the disks at once. The settings file and the saved folder are checked on the UI
/// thread before a search starts, so a saved folder on a network share that does not answer holds the
/// window until the share times out.
/// </remarks>
public sealed partial class GameFolderViewModel : INotifyPropertyChanged
{
    private readonly IDatFileLocator _locator;
    private readonly DesktopSettingsStore _store;
    private readonly IPathPicker _picker;
    private readonly OperationGate _gate;
    private readonly ILogger<GameFolderViewModel> _logger;
    private Task? _start;
    private Task? _scan;
    private IReadOnlyList<string> _loadNotes = [];
    private string? _lostFolder;
    private DatFileLocation? _offered;
    private bool _isSearching;
    private bool _isScanDropped;
    private bool _isPicking;
    private bool _isSavingOnItsOwn;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsPanelVisible { get; private set; }

    public string? PromptText { get; private set; }

    public bool IsQuestionVisible => _offered is not null;

    public IReadOnlyList<GameFolderCandidateViewModel> Candidates { get; private set; } = [];

    public bool IsCandidateListVisible => Candidates.Count > 0;

    /// <summary>What the load dropped from the settings file, or why a save failed.</summary>
    public string? StatusText { get; private set; }

    public bool IsStatusVisible => StatusText is not null;

    public ErrorReportViewModel Report { get; }

    public DelegateCommand ConfirmCommand { get; }

    public DelegateCommand DeclineCommand { get; }

    public DelegateCommand ChooseFolderCommand { get; }

    public DelegateCommand SearchAgainCommand { get; }

    /// <summary>Runs once. A second call returns the first run, so the window's own start and a test can both await it.</summary>
    public Task StartAsync() => _start ??= RunStartAsync();

    /// <summary>The window's own start: nothing awaits it, so a fault is logged when it happens.</summary>
    public void Start() => StartAsync().Forget(_logger);

    public void Confirm()
    {
        if (_offered is { } offered)
        {
            Use(FolderOf(offered));
        }
    }

    /// <summary>Saves nothing: a lost folder stays in the file until the player picks another one.</summary>
    public void Decline()
    {
        if (_offered is null)
        {
            return;
        }

        AskForFolder(HandPrompt());
    }

    /// <summary>A folder the player picks counts like the CLI's <c>-d</c>: chosen, so no question (ADR-0069 §2).</summary>
    public async Task ChooseFolderAsync()
    {
        if (_isPicking)
        {
            return;
        }

        DropPendingScan();
        SetPicking(true);
        try
        {
            string? folder = await _picker.PickGameFolderAsync();
            if (folder is null)
            {
                return;
            }

            if (!_store.ContainsGame(folder))
            {
                AskForFolder(SettingsTexts.NoGameIn(folder));
                return;
            }

            Use(folder);
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            ShowFailure(GameFolderTexts.ChooseFailed, ErrorReportFailures.From("choose the game folder", "GameFolder.ChooseFailed", ex));
        }
        finally
        {
            SetPicking(false);
        }
    }

    /// <summary>
    /// The same search as at start, asked for by the player (#1729). A saved folder that holds the game
    /// again is used with no question (ADR-0069 §3), as at start.
    /// </summary>
    public async Task SearchAgainAsync()
    {
        if (_isSearching || _isPicking)
        {
            return;
        }

        try
        {
            LogSearchStartedAgain(_logger);
            ShowStatus(null);
            if (_store.ContainsGame(_store.Current.GameFolder))
            {
                _lostFolder = null;
                HidePanel();
                return;
            }

            await SearchAsync();
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            SetSearching(false);
            AskForFolder(GameFolderTexts.NotFound);
        }
    }

    /// <summary>Called when the player starts choosing on their own, in the picker or the settings window.</summary>
    public void DropPendingScan()
    {
        _isScanDropped = true;
        if (!_isSearching)
        {
            return;
        }

        LogSearchDropped(_logger);
        SetSearching(false);
        AskForFolder(HandPrompt());
    }

    internal static string FolderOf(DatFileLocation location) =>
        Path.GetDirectoryName(location.Path) ?? location.Path;

    public GameFolderViewModel(
        IDatFileLocator locator,
        DesktopSettingsStore store,
        IPathPicker picker,
        OperationGate gate,
        ErrorReportViewModel report,
        ILogger<GameFolderViewModel> logger)
    {
        _locator = locator;
        _store = store;
        _picker = picker;
        _gate = gate;
        Report = report;
        _logger = logger;

        ConfirmCommand = new DelegateCommand(Confirm, () => _offered is not null);
        DeclineCommand = new DelegateCommand(Decline, () => _offered is not null);
        ChooseFolderCommand = new DelegateCommand(() => ChooseFolderAsync().Forget(_logger), () => !_isPicking);
        SearchAgainCommand = new DelegateCommand(() => SearchAgainAsync().Forget(_logger), () => !_isSearching && !_isPicking);
        _store.Saved += OnSettingsSaved;
    }

    /// <summary>
    /// The handlers and the store answer with values, so an exception here is a bug. It is logged, for
    /// the player's bug report, and the panel falls back to the folder button.
    /// </summary>
    private async Task RunStartAsync()
    {
        try
        {
            _loadNotes = _store.Load();
            ShowStatus(null);

            string? saved = _store.Current.GameFolder;
            if (_store.ContainsGame(saved))
            {
                return;
            }

            if (saved is not null)
            {
                _lostFolder = saved;
                LogSavedFolderLost(_logger, saved);
            }

            if (_isScanDropped)
            {
                AskForFolder(HandPrompt());
                return;
            }

            await SearchAsync();
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            SetSearching(false);
            AskForFolder(GameFolderTexts.NotFound);
        }
    }

    /// <summary>Joins the scan that still runs, or starts one.</summary>
    private Task SearchAsync()
    {
        SetSearching(true);
        ShowPanel(GameFolderTexts.Searching, null, []);
        if (_scan is { IsCompleted: false })
        {
            LogSearchJoinsRunningScan(_logger);
            return _scan;
        }

        _scan = RunScanAsync();
        return _scan;
    }

    /// <summary>
    /// The one handler of a scan, so a scan's result is offered at most once. After a drop the result
    /// waits for nobody, unless the player has started a new search since.
    /// </summary>
    private async Task RunScanAsync()
    {
        IReadOnlyList<DatFileLocation> locations = await LocateAsync();
        if (!_isSearching)
        {
            return;
        }

        try
        {
            SetSearching(false);
            Offer(locations);
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            AskForFolder(GameFolderTexts.NotFound);
        }
    }

    /// <summary>The scan walks every fixed drive when nothing known exists, so it runs off the UI thread.</summary>
    private async Task<IReadOnlyList<DatFileLocation>> LocateAsync()
    {
        try
        {
            Result<IReadOnlyList<DatFileLocation>> result = await Task.Run(() => _locator.LocateAll());
            return result.IsSuccess ? result.Value : [];
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            return [];
        }
    }

    private void Offer(IReadOnlyList<DatFileLocation> locations)
    {
        if (locations.Count == 0)
        {
            AskForFolder(_lostFolder is null ? GameFolderTexts.NotFound : GameFolderTexts.LostAndNotFound(_lostFolder));
            return;
        }

        if (locations.Count > 1)
        {
            ShowPanel(
                _lostFolder is null ? GameFolderTexts.SeveralFound : GameFolderTexts.SeveralFoundInstead(_lostFolder),
                null,
                locations.Select(location => new GameFolderCandidateViewModel(location, Choose)).ToList());
            return;
        }

        // After a file the load could not use (it may only be locked for now), the first save moves it
        // aside, so the player says yes to that save. While another operation holds the busy gate, the
        // save waits for the player's "Tak" too.
        DatFileLocation only = locations[0];
        if (_lostFolder is null && !only.NeedsConfirmation && !_store.HasUnusableFile && !_gate.IsBusy)
        {
            UseOnItsOwn(FolderOf(only));
            return;
        }

        string prompt = _lostFolder is null
            ? GameFolderTexts.FoundOne(FolderOf(only), only.Source, only.NeedsConfirmation)
            : GameFolderTexts.FoundInstead(_lostFolder, FolderOf(only), only.Source, only.NeedsConfirmation);
        ShowPanel(prompt, only, []);
    }

    private void Choose(GameFolderCandidateViewModel candidate)
    {
        if (Candidates.Contains(candidate))
        {
            Use(candidate.Folder);
        }
    }

    /// <summary>A save takes the busy gate, like the settings window's (#42); a busy gate keeps the panel open.</summary>
    private void Use(string folder)
    {
        if (!_gate.TryEnter())
        {
            ShowStatus(GameFolderTexts.Busy);
            return;
        }

        try
        {
            _store.Save(_store.Current with { GameFolder = folder });
            _lostFolder = null;
            HidePanel();
            if (_store.LastSaveFailure is { } failure)
            {
                ShowFailure(GameFolderTexts.SaveFailed, failure);
                return;
            }

            ShowStatus(null);
        }
        finally
        {
            _gate.Exit();
        }
    }

    /// <summary>The one save the player did not ask for: the load notes must outlive it.</summary>
    private void UseOnItsOwn(string folder)
    {
        _isSavingOnItsOwn = true;
        try
        {
            Use(folder);
        }
        finally
        {
            _isSavingOnItsOwn = false;
        }
    }

    /// <summary>
    /// A folder saved in the settings window ends the first run too. A save the player made that worked
    /// has replaced the file the load notes speak about, so they go. After any other save they stay,
    /// except that a file moved aside is now said to be moved.
    /// </summary>
    private void OnSettingsSaved(object? sender, SettingsSavedEventArgs e)
    {
        if (e.Written && !_isSavingOnItsOwn)
        {
            _loadNotes = [];
        }
        else if (e.FileSetAside)
        {
            _loadNotes = [SettingsTexts.FileSetAside];
        }

        ShowStatus(null);

        if (IsPanelVisible && _store.ContainsGame(_store.Current.GameFolder))
        {
            _lostFolder = null;
            HidePanel();
        }
    }

    private string HandPrompt() =>
        _lostFolder is null ? GameFolderTexts.ChooseByHand : GameFolderTexts.Lost(_lostFolder);

    private void AskForFolder(string prompt) => ShowPanel(prompt, null, []);

    private void ShowPanel(string prompt, DatFileLocation? offered, IReadOnlyList<GameFolderCandidateViewModel> candidates)
    {
        IsPanelVisible = true;
        PromptText = prompt;
        _offered = offered;
        Candidates = candidates;
        OnPanelChanged();
    }

    private void HidePanel()
    {
        IsPanelVisible = false;
        PromptText = null;
        _offered = null;
        Candidates = [];
        OnPanelChanged();
    }

    /// <summary>The load notes stay on screen next to any later message, until the player's own save works.</summary>
    private void ShowStatus(string? message)
    {
        Report.Clear();
        IEnumerable<string> lines = message is null ? _loadNotes : _loadNotes.Append(message);
        string text = string.Join(" ", lines);
        StatusText = text.Length == 0 ? null : text;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsStatusVisible));
    }

    private void ShowFailure(string message, ErrorReportFailure failure)
    {
        ShowStatus(message);
        Report.Offer(failure);
    }

    private void SetPicking(bool isPicking)
    {
        _isPicking = isPicking;
        ChooseFolderCommand.RaiseCanExecuteChanged();
        SearchAgainCommand.RaiseCanExecuteChanged();
    }

    private void SetSearching(bool isSearching)
    {
        _isSearching = isSearching;
        SearchAgainCommand.RaiseCanExecuteChanged();
    }

    private void OnPanelChanged()
    {
        OnPropertyChanged(nameof(IsPanelVisible));
        OnPropertyChanged(nameof(PromptText));
        OnPropertyChanged(nameof(IsQuestionVisible));
        OnPropertyChanged(nameof(Candidates));
        OnPropertyChanged(nameof(IsCandidateListVisible));
        ConfirmCommand.RaiseCanExecuteChanged();
        DeclineCommand.RaiseCanExecuteChanged();
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    [LoggerMessage(Level = LogLevel.Information, Message = "The saved game folder no longer holds the game file ({Folder}); the app looks for the game again")]
    private static partial void LogSavedFolderLost(ILogger logger, string folder);

    /// <summary>Tells a search the player cut short from one that found nothing; the locator logs what it found later (#1682).</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "The player started choosing the game folder while the search ran; the search's result will not be used")]
    private static partial void LogSearchDropped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The player started the search for the game again")]
    private static partial void LogSearchStartedAgain(ILogger logger);

    /// <summary>The scan cannot be cancelled, so a second one would read the disks at the same time.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "The new search waits for the scan that still runs and uses its result")]
    private static partial void LogSearchJoinsRunningScan(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "The desktop app's game-folder search or folder picker threw instead of returning a value")]
    private static partial void LogUnexpectedFailure(ILogger logger, Exception exception);
}

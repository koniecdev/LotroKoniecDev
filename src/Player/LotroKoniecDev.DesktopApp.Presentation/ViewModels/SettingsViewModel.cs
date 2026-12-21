using System.ComponentModel;
using System.Runtime.CompilerServices;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The settings window (#43). Save refuses a value the app could not use, so the file only ever holds
/// what the store accepts on the next start. A folder typed or picked here counts as the player's
/// choice, like the CLI's <c>-d</c> (ADR-0069 §2). The two consents are not part of the save: each switch saves
/// the moment it is toggled (spec 0021). „Spolszczenie” is part of the save, and „Napraw teksty” and its withdrawal
/// are actions of their own that „Anuluj” does not undo (spec 0022).
/// </summary>
public sealed partial class SettingsViewModel : INotifyPropertyChanged
{
    private readonly DesktopSettingsStore _store;
    private readonly ConsentStore _consent;
    private readonly IPathPicker _picker;
    private readonly IExplorer _explorer;
    private readonly OperationGate _gate;
    private readonly CleanStartRequests _cleanStarts;
    private readonly ILogger<SettingsViewModel> _logger;
    private bool _isPicking;

    /// <summary>The saved game may get a „Napraw teksty” request now (<see cref="CleanStartRequests.CanRequest"/>).</summary>
    private bool _canRepair;

    /// <summary>A request of the saved game waits, and its game file is not set aside yet.</summary>
    private bool _canWithdrawRepair;

    /// <summary>The error on screen is a consent write that failed, so the next write that works takes it away.</summary>
    private bool _isConsentErrorShown;

    /// <summary>The error on screen is a policy link that did not open, so a later click that works takes it away.</summary>
    private bool _isLinkErrorShown;

    /// <summary>The error the link's own error covers, with its report kept, so a later click that works brings it back.</summary>
    private string? _errorBeforeLink;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after a successful save or a cancel; the window closes itself.</summary>
    public event EventHandler? CloseRequested;

    public string GameFolder
    {
        get;
        set
        {
            SetField(ref field, value);
        }
    } = string.Empty;

    public string TranslationFile
    {
        get;
        set
        {
            SetField(ref field, value);
        }
    } = string.Empty;

    public bool TranslationEnabled
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged(nameof(TranslationEnabled));
            OnPropertyChanged(nameof(IsRepairVisible));
        }
    } = true;

    public string TranslationSwitchNote { get; } = SettingsTexts.TranslationSwitchNote;

    /// <summary>A clean start with the switch off would only give the game the English it gets anyway.</summary>
    public bool IsRepairVisible => TranslationEnabled;

    public string RepairNote { get; } = SettingsTexts.RepairNote;

    public string? RepairStatusText { get; private set; }

    public bool IsRepairStatusVisible => RepairStatusText is not null;

    /// <summary>A request of the saved game waits for its „Graj”, so the window offers its withdrawal instead of a second request.</summary>
    public bool IsRepairRequested { get; private set; }

    public bool IsRepairOffered => !IsRepairRequested;

    /// <summary>
    /// Saved the moment it changes, with no busy gate and no folder check: withdrawing a consent is as easy as giving
    /// it, also during a run (GDPR art. 7(3), spec 0021). "Anuluj" does not undo it.
    /// </summary>
    public bool AllowsCrashReports
    {
        get
        {
            return _consent.AllowsCrashReports;
        }
        set
        {
            SetConsent(value, _consent.AllowsCrashReports, _consent.SetCrashReports, nameof(AllowsCrashReports));
        }
    }

    /// <inheritdoc cref="AllowsCrashReports"/>
    public bool AllowsUsageStatistics
    {
        get
        {
            return _consent.AllowsUsageStatistics;
        }
        set
        {
            SetConsent(value, _consent.AllowsUsageStatistics, _consent.SetUsageStatistics, nameof(AllowsUsageStatistics));
        }
    }

    public string? ErrorText { get; private set; }

    public bool IsErrorVisible => ErrorText is not null;

    public ErrorReportViewModel Report { get; }

    public DelegateCommand BrowseGameFolderCommand { get; }

    public DelegateCommand BrowseTranslationFileCommand { get; }

    public DelegateCommand SaveCommand { get; }

    public DelegateCommand CancelCommand { get; }

    public DelegateCommand RepairTextsCommand { get; }

    public DelegateCommand WithdrawRepairCommand { get; }

    /// <summary>What each consent sends and to whom, for a player who gives one here for the first time.</summary>
    public DelegateCommand OpenPrivacyPolicyCommand { get; }

    /// <summary>Fills the fields from the settings in use, each time the window opens.</summary>
    public void BeginEdit()
    {
        DesktopSettings current = _store.Current;
        GameFolder = current.GameFolder ?? string.Empty;
        TranslationFile = current.TranslationFileOverride ?? string.Empty;
        TranslationEnabled = current.TranslationEnabled;
        RefreshRepair(SavedDatFilePath());
        SetRepairStatus(IsRepairRequested ? SettingsTexts.RepairRequested : null);
        OnPropertyChanged(nameof(AllowsCrashReports));
        OnPropertyChanged(nameof(AllowsUsageStatistics));
        ShowError(null);
    }

    /// <returns><c>true</c> when the settings were saved and the window may close.</returns>
    /// <remarks>A save takes the busy gate, so it never changes the game folder under a patch (#42).</remarks>
    public bool Save()
    {
        if (!_gate.TryEnter())
        {
            ShowError(SettingsTexts.Busy);
            return false;
        }

        try
        {
            return SaveChecked();
        }
        finally
        {
            _gate.Exit();
        }
    }

    public void Cancel() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// For the game in the saved folder, not the one typed above: the next „Graj” runs on the saved one. Takes the
    /// busy gate, so it never lands in the middle of a run, and asks again under it: the window can open during a run
    /// that sets the game file aside.
    /// </summary>
    public void RepairTexts()
    {
        if (!_gate.TryEnter())
        {
            ShowError(SettingsTexts.RepairBusy);
            return;
        }

        try
        {
            if (SavedGameOrShowWhy() is not { } datFilePath)
            {
                return;
            }

            if (!_cleanStarts.CanRequest(datFilePath))
            {
                RefreshRepair(datFilePath);
                ShowError(_cleanStarts.IsSetAside(datFilePath) ? SettingsTexts.RepairWhileSetAside : null);
                SetRepairStatus(IsRepairRequested ? SettingsTexts.RepairRequested : null);
                return;
            }

            Result requested = _cleanStarts.Request(datFilePath);
            RefreshRepair(datFilePath);
            if (requested.IsFailure)
            {
                ShowFailure(SettingsTexts.RepairFailed, ErrorReportFailures.From("ask for a clean start", requested.Error));
                return;
            }

            ShowError(null);
            SetRepairStatus(SettingsTexts.RepairRequested);
        }
        finally
        {
            _gate.Exit();
        }
    }

    /// <summary>
    /// Takes the busy gate as <see cref="RepairTexts"/> does. A „Graj” since the window opened may have set the game
    /// file aside, and then only that „Graj”'s settle may go on.
    /// </summary>
    public void WithdrawRepair()
    {
        if (!_gate.TryEnter())
        {
            ShowError(SettingsTexts.RepairBusy);
            return;
        }

        try
        {
            if (SavedGameOrShowWhy() is not { } datFilePath)
            {
                return;
            }

            if (!_cleanStarts.CanWithdraw(datFilePath))
            {
                RefreshRepair(datFilePath);
                ShowError(IsRepairRequested ? SettingsTexts.RepairWithdrawTooLate : null);
                SetRepairStatus(IsRepairRequested ? SettingsTexts.RepairRequested : null);
                return;
            }

            Result withdrawn = _cleanStarts.Withdraw(datFilePath);
            RefreshRepair(datFilePath);
            if (withdrawn.IsFailure)
            {
                ShowFailure(SettingsTexts.RepairWithdrawFailed, ErrorReportFailures.From("withdraw a clean start", withdrawn.Error));
                return;
            }

            ShowError(null);
            SetRepairStatus(SettingsTexts.RepairWithdrawn);
        }
        finally
        {
            _gate.Exit();
        }
    }

    public Task BrowseGameFolderAsync() => BrowseAsync(_picker.PickGameFolderAsync, path => GameFolder = path);

    public Task BrowseTranslationFileAsync() => BrowseAsync(_picker.PickTranslationFileAsync, path => TranslationFile = path);

    public SettingsViewModel(
        DesktopSettingsStore store,
        ConsentStore consent,
        IPathPicker picker,
        IExplorer explorer,
        OperationGate gate,
        CleanStartRequests cleanStarts,
        ErrorReportViewModel report,
        ILogger<SettingsViewModel> logger)
    {
        _store = store;
        _consent = consent;
        _picker = picker;
        _explorer = explorer;
        _gate = gate;
        _cleanStarts = cleanStarts;
        Report = report;
        _logger = logger;

        BrowseGameFolderCommand = new DelegateCommand(() => BrowseGameFolderAsync().Forget(_logger), () => !_isPicking);
        BrowseTranslationFileCommand = new DelegateCommand(() => BrowseTranslationFileAsync().Forget(_logger), () => !_isPicking);
        // Not disabled by the busy gate: a click then says why nothing was saved. Both close the window, and no
        // other window shows the number of a report that is on its way (spec 0020).
        SaveCommand = new DelegateCommand(() => Save(), () => !_isPicking && !Report.IsSending);
        CancelCommand = new DelegateCommand(Cancel, () => !Report.IsSending);
        RepairTextsCommand = new DelegateCommand(RepairTexts, () => _canRepair && !Report.IsSending);
        WithdrawRepairCommand = new DelegateCommand(WithdrawRepair, () => _canWithdrawRepair && !Report.IsSending);
        OpenPrivacyPolicyCommand = new DelegateCommand(OpenPrivacyPolicy, () => true);
        Report.PropertyChanged += OnReportChanged;
    }

    private void OnReportChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ErrorReportViewModel.IsSending))
        {
            SaveCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
            RepairTextsCommand.RaiseCanExecuteChanged();
            WithdrawRepairCommand.RaiseCanExecuteChanged();
        }
    }

    private bool SaveChecked()
    {
        string folder = WithoutQuotes(GameFolder);
        string translationFile = WithoutQuotes(TranslationFile);

        if (!_store.ContainsGame(folder))
        {
            ShowError(folder.Length == 0 ? SettingsTexts.NoGameFolder : SettingsTexts.NoGameIn(folder));
            return false;
        }

        if (translationFile.Length > 0 && !_store.TranslationFileExists(translationFile))
        {
            ShowError(SettingsTexts.TranslationFileMissingOnSave);
            return false;
        }

        _store.Save(_store.Current with
        {
            GameFolder = folder,
            TranslationFileOverride = translationFile.Length == 0 ? null : translationFile,
            TranslationEnabled = TranslationEnabled
        });
        if (_store.LastSaveFailure is { } failure)
        {
            ShowFailure(SettingsTexts.SaveFailed, failure);
            return false;
        }

        ShowError(null);
        CloseRequested?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The window's own error line, because the report panel stays hidden while there is no report.</summary>
    private void OpenPrivacyPolicy()
    {
        if (_explorer.Open(ErrorReportViewModel.PrivacyPolicyAddress))
        {
            if (_isLinkErrorShown)
            {
                _isLinkErrorShown = false;
                SetErrorText(_errorBeforeLink);
            }

            return;
        }

        if (!_isLinkErrorShown)
        {
            _errorBeforeLink = ErrorText;
        }

        SetErrorText(ErrorReportTexts.NotOpened(ErrorReportViewModel.PrivacyPolicyAddress));
        _isLinkErrorShown = true;
    }

    private void SetConsent(bool value, bool current, Func<bool, bool> save, string propertyName)
    {
        if (value == current)
        {
            return;
        }

        if (save(value))
        {
            // The whole answer is saved now, so the error about an earlier write is no longer true.
            if (_isConsentErrorShown)
            {
                ShowError(null);
            }
        }
        else if (_consent.LastSaveFailure is { } failure)
        {
            ShowFailure(
                _consent.IsDeletedAfterFailedSave ? ConsentTexts.SaveFailedAsksAgain : ConsentTexts.SaveFailedOldChoiceReturns,
                failure);
            _isConsentErrorShown = true;
        }

        OnPropertyChanged(propertyName);
    }

    /// <summary>A cancelled dialog leaves the field as it was.</summary>
    private async Task BrowseAsync(Func<Task<string?>> pick, Action<string> apply)
    {
        if (_isPicking)
        {
            return;
        }

        SetPicking(true);
        try
        {
            string? path = await pick();
            if (path is not null)
            {
                apply(path);
            }
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            ShowFailure(SettingsTexts.PickerFailed, ErrorReportFailures.From("choose a path in the settings", "Settings.PickerFailed", ex));
        }
        finally
        {
            SetPicking(false);
        }
    }

    private string? SavedDatFilePath() =>
        _store.Current.GameFolder is { } folder && _store.ContainsGame(folder)
            ? Path.Combine(folder, DatFileConstants.DatFileName)
            : null;

    /// <returns>The saved game file, or <c>null</c> after the error that says why there is none.</returns>
    private string? SavedGameOrShowWhy()
    {
        if (SavedDatFilePath() is { } datFilePath)
        {
            return datFilePath;
        }

        RefreshRepair(null);
        ShowError(_store.Current.GameFolder is { } folder ? SettingsTexts.NoGameIn(folder) : SettingsTexts.NoGameFolder);
        return null;
    }

    /// <summary>Reads the request again from the markers, so the window never offers a button for a state that is gone.</summary>
    private void RefreshRepair(string? datFilePath)
    {
        _canRepair = datFilePath is not null && _cleanStarts.CanRequest(datFilePath);
        _canWithdrawRepair = datFilePath is not null && _cleanStarts.CanWithdraw(datFilePath);
        IsRepairRequested = datFilePath is not null && _cleanStarts.IsRequested(datFilePath);
        OnPropertyChanged(nameof(IsRepairRequested));
        OnPropertyChanged(nameof(IsRepairOffered));
        RepairTextsCommand.RaiseCanExecuteChanged();
        WithdrawRepairCommand.RaiseCanExecuteChanged();
    }

    private void SetRepairStatus(string? text)
    {
        RepairStatusText = text;
        OnPropertyChanged(nameof(RepairStatusText));
        OnPropertyChanged(nameof(IsRepairStatusVisible));
    }

    /// <summary>Explorer's "Copy as path" puts quotes around the path.</summary>
    private static string WithoutQuotes(string value)
    {
        string trimmed = value.Trim();
        return trimmed is ['"', .., '"'] ? trimmed[1..^1].Trim() : trimmed;
    }

    private void SetPicking(bool isPicking)
    {
        _isPicking = isPicking;
        BrowseGameFolderCommand.RaiseCanExecuteChanged();
        BrowseTranslationFileCommand.RaiseCanExecuteChanged();
        SaveCommand.RaiseCanExecuteChanged();
    }

    /// <summary>An error the player can fix here, so it offers no report.</summary>
    private void ShowError(string? text)
    {
        _isConsentErrorShown = false;
        _isLinkErrorShown = false;
        _errorBeforeLink = null;
        Report.Clear();
        SetErrorText(text);
    }

    /// <summary>Leaves the report of an earlier error where it is.</summary>
    private void SetErrorText(string? text)
    {
        ErrorText = text;
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(IsErrorVisible));
    }

    private void ShowFailure(string text, ErrorReportFailure failure)
    {
        ShowError(text);
        Report.Offer(failure);
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName);
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    [LoggerMessage(Level = LogLevel.Error, Message = "The settings window's file or folder picker threw instead of returning a path")]
    private static partial void LogUnexpectedFailure(ILogger logger, Exception exception);
}

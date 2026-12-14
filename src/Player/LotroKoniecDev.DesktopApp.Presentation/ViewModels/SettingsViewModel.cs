using System.ComponentModel;
using System.Runtime.CompilerServices;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The settings window (#43). Save refuses a value the app could not use, so the file only ever holds
/// what the store accepts on the next start. A folder typed or picked here counts as the player's
/// choice, like the CLI's <c>-d</c> (ADR-0069 §2). The two consents are not part of the save: each switch saves
/// the moment it is toggled (spec 0021).
/// </summary>
public sealed partial class SettingsViewModel : INotifyPropertyChanged
{
    private readonly DesktopSettingsStore _store;
    private readonly ConsentStore _consent;
    private readonly IPathPicker _picker;
    private readonly IExplorer _explorer;
    private readonly OperationGate _gate;
    private readonly ILogger<SettingsViewModel> _logger;
    private bool _isPicking;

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

    /// <summary>What each consent sends and to whom, for a player who gives one here for the first time.</summary>
    public DelegateCommand OpenPrivacyPolicyCommand { get; }

    /// <summary>Fills the fields from the settings in use, each time the window opens.</summary>
    public void BeginEdit()
    {
        DesktopSettings current = _store.Current;
        GameFolder = current.GameFolder ?? string.Empty;
        TranslationFile = current.TranslationFileOverride ?? string.Empty;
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

    public Task BrowseGameFolderAsync() => BrowseAsync(_picker.PickGameFolderAsync, path => GameFolder = path);

    public Task BrowseTranslationFileAsync() => BrowseAsync(_picker.PickTranslationFileAsync, path => TranslationFile = path);

    public SettingsViewModel(
        DesktopSettingsStore store,
        ConsentStore consent,
        IPathPicker picker,
        IExplorer explorer,
        OperationGate gate,
        ErrorReportViewModel report,
        ILogger<SettingsViewModel> logger)
    {
        _store = store;
        _consent = consent;
        _picker = picker;
        _explorer = explorer;
        _gate = gate;
        Report = report;
        _logger = logger;

        BrowseGameFolderCommand = new DelegateCommand(() => BrowseGameFolderAsync().Forget(_logger), () => !_isPicking);
        BrowseTranslationFileCommand = new DelegateCommand(() => BrowseTranslationFileAsync().Forget(_logger), () => !_isPicking);
        // Not disabled by the busy gate: a click then says why nothing was saved. Both close the window, and no
        // other window shows the number of a report that is on its way (spec 0020).
        SaveCommand = new DelegateCommand(() => Save(), () => !_isPicking && !Report.IsSending);
        CancelCommand = new DelegateCommand(Cancel, () => !Report.IsSending);
        OpenPrivacyPolicyCommand = new DelegateCommand(OpenPrivacyPolicy, () => true);
        Report.PropertyChanged += OnReportChanged;
    }

    private void OnReportChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ErrorReportViewModel.IsSending))
        {
            SaveCommand.RaiseCanExecuteChanged();
            CancelCommand.RaiseCanExecuteChanged();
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

        _store.Save(new DesktopSettings(
            folder,
            translationFile.Length == 0 ? null : translationFile));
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
            ShowFailure(ConsentTexts.SaveFailed, failure);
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

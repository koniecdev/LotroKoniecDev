using System.ComponentModel;
using System.Runtime.CompilerServices;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;

namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

/// <summary>
/// The question after the main window opens (spec 0021). Both boxes start unticked, and "Dalej" works with none
/// ticked. The window's own close touches no file, so the "asked, both off" written before it stands, unless a
/// failed "Dalej" deleted it.
/// </summary>
public sealed class ConsentViewModel : INotifyPropertyChanged
{
    private readonly ConsentStore _store;
    private readonly IExplorer _explorer;

    /// <summary>"Dalej" could not write the answer, so the answer in use is the one held for this run.</summary>
    private bool _hasUnsavedAnswer;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after "Dalej" saved the answer; the window closes itself.</summary>
    public event EventHandler? CloseRequested;

    public bool AllowsCrashReports
    {
        get;
        set
        {
            SetField(ref field, value);
        }
    }

    public bool AllowsUsageStatistics
    {
        get;
        set
        {
            SetField(ref field, value);
        }
    }

    public string? ErrorText { get; private set; }

    public bool IsErrorVisible => ErrorText is not null;

    public ErrorReportViewModel Report { get; }

    public DelegateCommand ContinueCommand { get; }

    public DelegateCommand OpenPrivacyPolicyCommand { get; }

    /// <returns><c>true</c> when the answer was saved and the window may close.</returns>
    public bool Continue()
    {
        if (_store.Answer(AllowsCrashReports, AllowsUsageStatistics))
        {
            _hasUnsavedAnswer = false;
            ShowError(null);
            CloseRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }

        _hasUnsavedAnswer = true;
        ShowError(SaveFailedText());
        if (_store.LastSaveFailure is { } failure)
        {
            Report.Offer(failure);
        }

        return false;
    }

    /// <summary>
    /// The window closed some other way than "Dalej". After a "Dalej" whose write failed, the answer held for the run
    /// becomes the boxes as the player last saw them, so the app never sends against what the window showed. The disk
    /// stays as that "Dalej" left it, so the error about the next start holds (#1791).
    /// </summary>
    public void Closed()
    {
        if (_hasUnsavedAnswer)
        {
            _store.HoldForThisRun(AllowsCrashReports, AllowsUsageStatistics);
        }
    }

    public ConsentViewModel(ConsentStore store, IExplorer explorer, ErrorReportViewModel report)
    {
        _store = store;
        _explorer = explorer;
        Report = report;

        // Not while a report of a failed save is on its way: the window then holds the only copy of its number.
        ContinueCommand = new DelegateCommand(() => Continue(), () => !Report.IsSending);
        OpenPrivacyPolicyCommand = new DelegateCommand(OpenPrivacyPolicy, () => true);
        Report.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ErrorReportViewModel.IsSending))
            {
                ContinueCommand.RaiseCanExecuteChanged();
            }
        };
    }

    /// <summary>A later click that works takes away only the link's own error, never one about the save.</summary>
    private void OpenPrivacyPolicy()
    {
        string notOpened = ErrorReportTexts.NotOpened(ErrorReportViewModel.PrivacyPolicyAddress);
        if (!_explorer.Open(ErrorReportViewModel.PrivacyPolicyAddress))
        {
            ShowError(notOpened);
        }
        else if (ErrorText == notOpened)
        {
            // Back to the error about a failed "Dalej", with its report, when there is one.
            ShowError(_hasUnsavedAnswer ? SaveFailedText() : null);
        }
    }

    /// <summary>Nothing else saves while this modal window is open, so the store still holds the failed "Dalej".</summary>
    private string SaveFailedText() =>
        _store.IsDeletedAfterFailedSave ? ConsentTexts.SaveFailedAsksAgain : ConsentTexts.QuestionSaveFailedBothOff;

    private void ShowError(string? text)
    {
        if (text is null)
        {
            Report.Clear();
        }

        ErrorText = text;
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(IsErrorVisible));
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
}

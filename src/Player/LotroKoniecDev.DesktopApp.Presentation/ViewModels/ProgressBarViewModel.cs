using System.ComponentModel;
using Avalonia.Threading;
using LotroKoniecDev.Application;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The progress bar of the start window and the main window, and the app's progress port, as
/// <c>ConsoleProgressReporter</c> is the CLI's: the update handler injects it, and „Graj” passes it in
/// the launch command. One object plays both parts, so the windows and the handlers share it without
/// depending on each other.
/// </summary>
/// <remarks>
/// The handlers report from whatever thread they run on, and Avalonia only lets the UI thread change a
/// bound property, so every change is posted to the UI thread. Posts of one priority run in order, so
/// a percent or a switch sent after a report always lands after it.
/// </remarks>
public sealed class ProgressBarViewModel : IProgress<OperationProgress>, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public int Percent
    {
        get;
        internal set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Percent)));
        }
    }

    /// <summary>
    /// A bar that moves with no percent, for a step that sends no reports (a download, the checks before
    /// a write). A report ends it, because a report is a percent to show.
    /// </summary>
    public bool IsIndeterminate
    {
        get;
        internal set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsIndeterminate)));
        }
    }

    public void Report(OperationProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);

        int percent = ToPercent(value);
        Dispatcher.UIThread.Post(() =>
        {
            Percent = percent;
            IsIndeterminate = false;
        });
    }

    public void SetIndeterminate(bool isIndeterminate) =>
        Dispatcher.UIThread.Post(() => IsIndeterminate = isIndeterminate);

    /// <summary>
    /// A report with nothing left to do counts as done, the same rule as
    /// <see cref="OperationProgress.IsCompleted"/>. A total of zero or less never reaches the division.
    /// </summary>
    private static int ToPercent(OperationProgress progress)
    {
        if (progress.IsCompleted)
        {
            return 100;
        }

        if (progress.Total <= 0)
        {
            return 0;
        }

        long percent = (long)progress.Current * 100 / progress.Total;
        return (int)Math.Clamp(percent, 0, 100);
    }
}

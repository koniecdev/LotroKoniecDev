using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;

namespace LotroKoniecDev.DesktopApp.Presentation.Views;

public sealed partial class MainWindow : Window
{
    private readonly WorkAreaKeeper _workAreaKeeper;

    /// <inheritdoc cref="WorkAreaKeeper.WorkAreaSource"/>
    internal Func<PixelRect?>? WorkAreaSource
    {
        init
        {
            _workAreaKeeper.WorkAreaSource = value;
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        _workAreaKeeper = new WorkAreaKeeper(this);
    }

    /// <summary>
    /// The first run starts once the window is on screen. Its questions are panels inside this window,
    /// and the disk scan runs in the background, so a slow one never holds the window back. The update
    /// ran in the start window before this window was built (spec 0016).
    /// </summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.GameFolder.Start();
        }
    }

    /// <summary>
    /// Every close waits for a „Graj” run, whatever its reason: the end of the app disposes the
    /// game file's handler, which closes its native handles under a write still in progress. The one
    /// exception is the run's download, which every close stops (#1381). A Windows log-off closes windows as
    /// an application shutdown, not an OS one. The update runs in the start window before this window exists,
    /// so it never overlaps a run (spec 0016).
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (DataContext is MainWindowViewModel viewModel
            && viewModel.PatchAndPlay.RefuseClose())
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            SettingsWindow settingsWindow = new() { DataContext = viewModel.OpenSettings() };
            _ = settingsWindow.ShowDialog(this);
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;

namespace LotroKoniecDev.DesktopApp.Presentation.Views;

public sealed partial class SettingsWindow : Window
{
    private readonly WorkAreaKeeper _workAreaKeeper;
    private SettingsViewModel? _viewModel;

    /// <inheritdoc cref="WorkAreaKeeper.WorkAreaSource"/>
    internal Func<PixelRect?>? WorkAreaSource
    {
        init
        {
            _workAreaKeeper.WorkAreaSource = value;
        }
    }

    public SettingsWindow()
    {
        InitializeComponent();
        _workAreaKeeper = new WorkAreaKeeper(this);
    }

    /// <summary>The view model lives as long as the app, so the window lets go of its event when it closes.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (DataContext is SettingsViewModel viewModel)
        {
            _viewModel = viewModel;
            _viewModel.CloseRequested += OnCloseRequested;
        }
    }

    /// <summary>The player's close waits for a report that is on its way, as the two buttons do (spec 0020).</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (PlayersCloseRule.IsByThePlayer(e) && DataContext is SettingsViewModel { Report.IsSending: true })
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel?.CloseRequested -= OnCloseRequested;
        _viewModel = null;

        base.OnClosed(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();
}

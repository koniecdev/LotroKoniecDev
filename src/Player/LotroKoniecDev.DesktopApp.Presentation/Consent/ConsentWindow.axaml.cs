using Avalonia;
using Avalonia.Controls;
using LotroKoniecDev.DesktopApp.Presentation.Views;

namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

public sealed partial class ConsentWindow : Window
{
    private readonly WorkAreaKeeper _workAreaKeeper;
    private ConsentViewModel? _viewModel;
    private bool _isClosedByContinue;

    /// <inheritdoc cref="WorkAreaKeeper.WorkAreaSource"/>
    internal Func<PixelRect?>? WorkAreaSource
    {
        init
        {
            _workAreaKeeper.WorkAreaSource = value;
        }
    }

    public ConsentWindow()
    {
        InitializeComponent();
        _workAreaKeeper = new WorkAreaKeeper(this);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (DataContext is ConsentViewModel viewModel)
        {
            _viewModel = viewModel;
            _viewModel.CloseRequested += OnCloseRequested;
        }
    }

    /// <summary>The player's close waits for a report that is on its way: no other window shows its number (spec 0020).</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (PlayersCloseRule.IsByThePlayer(e) && DataContext is ConsentViewModel { Report.IsSending: true })
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!_isClosedByContinue)
        {
            _viewModel?.Closed();
        }

        _viewModel?.CloseRequested -= OnCloseRequested;
        _viewModel = null;

        base.OnClosed(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        _isClosedByContinue = true;
        Close();
    }
}

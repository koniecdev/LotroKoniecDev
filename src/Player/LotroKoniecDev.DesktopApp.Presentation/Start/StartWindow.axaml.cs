using Avalonia.Controls;

namespace LotroKoniecDev.DesktopApp.Presentation.Start;

public sealed partial class StartWindow : Window
{
    public StartWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (DataContext is StartWindowViewModel viewModel
            && StartWindowClosePolicy.Refuses(viewModel.Phase, e.CloseReason, e.IsProgrammatic))
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }
}

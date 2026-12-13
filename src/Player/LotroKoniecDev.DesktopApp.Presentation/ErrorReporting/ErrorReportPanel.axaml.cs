using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>The report's note, link, buttons and outcome: next to each error, and inside the report window (spec 0020).</summary>
public sealed partial class ErrorReportPanel : UserControl
{
    public static readonly StyledProperty<bool> OffersPreviewProperty =
        AvaloniaProperty.Register<ErrorReportPanel, bool>(nameof(OffersPreview), defaultValue: true);

    /// <summary>The report window is the preview, so it turns this off.</summary>
    public bool OffersPreview
    {
        get
        {
            return GetValue(OffersPreviewProperty);
        }
        set
        {
            SetValue(OffersPreviewProperty, value);
        }
    }

    public ErrorReportPanel()
    {
        InitializeComponent();
    }

    private void OnCopyingNumber(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ErrorReportViewModel viewModel && sender is SelectableTextBlock { SelectedText: { Length: > 0 } selection })
        {
            e.Handled = true;
            viewModel.CopySelection(selection);
        }
    }

    private void OnPreviewClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ErrorReportViewModel viewModel && TopLevel.GetTopLevel(this) is Window owner)
        {
            ErrorReportWindow window = new() { DataContext = viewModel };
            _ = window.ShowDialog(owner);
        }
    }
}

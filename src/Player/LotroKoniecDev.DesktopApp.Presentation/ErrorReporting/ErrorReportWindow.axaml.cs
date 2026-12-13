using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Views;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>The preview of a report, with the comment (spec 0020). After a crash it also asks the question. Closing it sends nothing.</summary>
public sealed partial class ErrorReportWindow : Window
{
    /// <summary>The field's own limit, so the player sees where the text ends.</summary>
    public const int MaxCommentLength = ErrorReportBuilder.MaxCommentLength;

    private readonly WorkAreaKeeper _workAreaKeeper;

    /// <inheritdoc cref="WorkAreaKeeper.WorkAreaSource"/>
    internal Func<PixelRect?>? WorkAreaSource
    {
        init
        {
            _workAreaKeeper.WorkAreaSource = value;
        }
    }

    public ErrorReportWindow()
    {
        InitializeComponent();
        _workAreaKeeper = new WorkAreaKeeper(this);
    }

    /// <summary>
    /// After a crash no other window shows the report, so a close during the send would lose its number. Only the
    /// player's own close waits: a Windows shutdown and the installer's close pass, as in the start window.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (PlayersCloseRule.IsByThePlayer(e) && DataContext is ErrorReportViewModel { IsWindowCloseAllowed: false })
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    private void OnCopyingText(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ErrorReportViewModel viewModel && sender is TextBox { SelectedText: { Length: > 0 } selection })
        {
            e.Handled = true;
            viewModel.CopySelection(selection);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}

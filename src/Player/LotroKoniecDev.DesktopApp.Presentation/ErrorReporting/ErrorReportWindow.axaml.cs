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

    public ErrorReportWindow()
    {
        InitializeComponent();
    }

    /// <summary>The owner can be the small start window, so centring on it can put a tall window off a small screen (#1463).</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (Screens.ScreenFromWindow(this)?.WorkingArea is not { } workArea)
        {
            return;
        }

        double frameHeight = (FrameSize ?? ClientSize).Height;
        if (ScreenFit.MaxClientHeight(workArea, DesktopScaling, frameHeight - ClientSize.Height) is { } maxHeight)
        {
            MaxHeight = maxHeight;
        }

        int top = ScreenFit.FitTop(workArea, Position.Y, (int)Math.Ceiling(frameHeight * DesktopScaling));
        if (top != Position.Y)
        {
            Position = new PixelPoint(Position.X, top);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}

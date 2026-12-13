using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LotroKoniecDev.DesktopApp.Presentation.Views;

/// <summary>
/// Keeps a window inside the work area of its screen while it is open (#1463). The windows size themselves to
/// their content, which grows after they are placed (a found game, a failed send), and Windows keeps their
/// top where it was. So the height is limited, every resize moves the window back in, and the content scrolls.
/// </summary>
internal sealed class WorkAreaKeeper
{
    private readonly Window _window;
    private bool _isOpened;

    /// <summary>Stands in for the screen's work area in tests: the headless platform has one fixed screen.</summary>
    public Func<PixelRect?>? WorkAreaSource { get; set; }

    public WorkAreaKeeper(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        _window = window;
        _window.Opened += OnOpened;
        _window.Resized += OnResized;

        // A move alone only sets the limit, because the player put the window there. If the new limit makes
        // the window shorter, the resize moves it back into the work area.
        _window.PositionChanged += (_, _) => LimitHeight();
        _window.ScalingChanged += (_, _) => LimitHeight();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        _isOpened = true;
        LimitHeight();
        Dispatcher.UIThread.Post(FitIntoWorkArea);
    }

    /// <summary>
    /// The move is posted: on Windows a resize arrives inside the layout pass, and a restore reports its size
    /// before its state.
    /// </summary>
    private void OnResized(object? sender, WindowResizedEventArgs e) => Dispatcher.UIThread.Post(FitIntoWorkArea);

    private void LimitHeight()
    {
        if (!_isOpened || !_window.IsVisible || CurrentWorkArea() is not { } workArea)
        {
            return;
        }

        if (ScreenFit.MaxClientHeight(workArea, _window.DesktopScaling, TitleBarHeight()) is { } maxHeight)
        {
            _window.MaxHeight = maxHeight;
        }
    }

    private void FitIntoWorkArea()
    {
        if (!_isOpened
            || !_window.IsVisible
            || _window.WindowState == WindowState.Minimized
            || CurrentWorkArea() is not { } workArea)
        {
            return;
        }

        int frameHeight = (int)Math.Ceiling((_window.FrameSize ?? _window.ClientSize).Height * _window.DesktopScaling);
        int top = ScreenFit.FitTop(workArea, _window.Position.Y, frameHeight);
        if (top != _window.Position.Y)
        {
            _window.Position = new PixelPoint(_window.Position.X, top);
        }
    }

    private PixelRect? CurrentWorkArea() =>
        WorkAreaSource is not null ? WorkAreaSource() : _window.Screens.ScreenFromWindow(_window)?.WorkingArea;

    /// <summary>The height limit covers only the client area, so the title bar comes off the work area.</summary>
    private double TitleBarHeight() => (_window.FrameSize ?? _window.ClientSize).Height - _window.ClientSize.Height;
}

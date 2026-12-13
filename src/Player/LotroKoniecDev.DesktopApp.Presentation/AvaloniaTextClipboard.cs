using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Reaches the clipboard through the app's main window, which it looks up on every call: DI builds this object
/// before Avalonia starts. Windows has one clipboard, so it does not matter which window asks.
/// </summary>
internal sealed class AvaloniaTextClipboard : ITextClipboard
{
    private readonly Func<IApplicationLifetime?> _currentLifetime;

    public async Task<bool> SetTextAsync(string text)
    {
        if (_currentLifetime() is not IClassicDesktopStyleApplicationLifetime { MainWindow.Clipboard: { } clipboard })
        {
            return false;
        }

        await clipboard.SetTextAsync(text);
        return true;
    }

    public AvaloniaTextClipboard()
        : this(() => Avalonia.Application.Current?.ApplicationLifetime)
    {
    }

    /// <summary>For tests: Avalonia refuses a new lifetime once the app has started.</summary>
    internal AvaloniaTextClipboard(Func<IApplicationLifetime?> currentLifetime)
    {
        _currentLifetime = currentLifetime;
    }
}

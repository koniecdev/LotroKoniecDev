using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Reaches the clipboard through the app's main window, which it looks up on every call: DI builds this object
/// before Avalonia starts. Windows has one clipboard, so it does not matter which window asks.
/// </summary>
internal sealed class AvaloniaTextClipboard : ITextClipboard
{
    private readonly Func<IClipboard?> _currentClipboard;

    /// <remarks>
    /// Windows only remembers which program holds the text and asks it at the paste. The flush hands the text
    /// over, so it is still there when the player closes the app before they paste it on Discord.
    /// </remarks>
    public async Task<bool> SetTextAsync(string text)
    {
        if (_currentClipboard() is not { } clipboard)
        {
            return false;
        }

        await clipboard.SetTextAsync(text);
        await clipboard.FlushAsync();
        return true;
    }

    public AvaloniaTextClipboard()
        : this(() => (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow?.Clipboard)
    {
    }

    /// <summary>For tests: Avalonia refuses a new lifetime once the app has started.</summary>
    internal AvaloniaTextClipboard(Func<IClipboard?> currentClipboard)
    {
        _currentClipboard = currentClipboard;
    }
}

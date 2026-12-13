using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>Reaches the clipboard through the open window, which it looks up on every call, as <see cref="AvaloniaPathPicker"/> does.</summary>
internal sealed class AvaloniaTextClipboard : ITextClipboard
{
    private readonly Func<IApplicationLifetime?> _currentLifetime;

    public async Task<bool> SetTextAsync(string text)
    {
        if (_currentLifetime() is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return false;
        }

        Window? window = desktop.Windows.FirstOrDefault(candidate => candidate.IsActive) ?? desktop.MainWindow;
        if (window?.Clipboard is not { } clipboard)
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

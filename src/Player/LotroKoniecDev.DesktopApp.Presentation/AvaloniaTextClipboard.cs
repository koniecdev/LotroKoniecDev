using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>Reaches the clipboard through the open window, which it looks up on every call, as <see cref="AvaloniaPathPicker"/> does.</summary>
internal sealed class AvaloniaTextClipboard : ITextClipboard
{
    public async Task<bool> SetTextAsync(string text)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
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
}

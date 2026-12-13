using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation;

/// <summary>
/// Reaches the clipboard through the app's main window, which it looks up on every call: DI builds this object
/// before Avalonia starts. Windows has one clipboard, so it does not matter which window asks.
/// </summary>
internal sealed partial class AvaloniaTextClipboard : ITextClipboard
{
    private readonly Func<IApplicationLifetime?> _currentLifetime;
    private readonly ILogger<AvaloniaTextClipboard> _logger;

    public async Task<bool> SetTextAsync(string text)
    {
        if (_currentLifetime() is not IClassicDesktopStyleApplicationLifetime { MainWindow.Clipboard: { } clipboard })
        {
            return false;
        }

        await CopyAsync(clipboard, text);
        return true;
    }

    /// <remarks>
    /// The flush gives Windows the text at once, so it is still there when the app crashes before the player
    /// pastes it. Without the flush the text can be pasted as long as the app runs, and
    /// <see cref="IClipboardKeeper"/> tries again at the end, so a failed one does not mean a failed copy.
    /// </remarks>
    internal async Task CopyAsync(IClipboard clipboard, string text)
    {
        await clipboard.SetTextAsync(text);
        try
        {
            await clipboard.FlushAsync();
        }
        catch (Exception ex)
        {
            LogNotHandedOver(_logger, ex);
        }
    }

    public AvaloniaTextClipboard(ILogger<AvaloniaTextClipboard> logger)
        : this(() => Avalonia.Application.Current?.ApplicationLifetime, logger)
    {
    }

    /// <summary>For tests: Avalonia refuses a new lifetime once the app has started.</summary>
    internal AvaloniaTextClipboard(Func<IApplicationLifetime?> currentLifetime, ILogger<AvaloniaTextClipboard> logger)
    {
        _currentLifetime = currentLifetime;
        _logger = logger;
    }

    /// <summary>Another program can hold the clipboard for a moment, so it is no Warning (#977).</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "The copied text is on the clipboard, but Windows did not take it over yet")]
    private static partial void LogNotHandedOver(ILogger logger, Exception exception);
}

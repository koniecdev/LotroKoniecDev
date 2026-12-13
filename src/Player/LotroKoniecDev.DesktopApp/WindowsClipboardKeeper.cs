using System.Runtime.InteropServices;
using LotroKoniecDev.DesktopApp.Presentation;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp;

/// <summary>Hands what the app holds on the clipboard over to Windows.</summary>
internal sealed partial class WindowsClipboardKeeper : IClipboardKeeper
{
    private readonly ILogger<WindowsClipboardKeeper> _logger;

    /// <remarks>
    /// Avalonia's own <c>FlushAsync</c> waits before the call, and nothing runs after that wait once the app ends.
    /// The result is dropped: Windows answers with an error also when the player copied nothing in the app.
    /// </remarks>
    public void KeepAfterExit()
    {
        try
        {
            _ = OleFlushClipboard();
        }
        catch (Exception ex)
        {
            // Wine or Proton may lack the call, and it must not get in the way of the exit.
            LogKeepFailed(_logger, ex);
        }
    }

    public WindowsClipboardKeeper(ILogger<WindowsClipboardKeeper> logger)
    {
        _logger = logger;
    }

    [LibraryImport("ole32.dll")]
    private static partial int OleFlushClipboard();

    [LoggerMessage(Level = LogLevel.Warning, Message = "The text copied in the app could not be handed over to Windows")]
    private static partial void LogKeepFailed(ILogger logger, Exception exception);
}

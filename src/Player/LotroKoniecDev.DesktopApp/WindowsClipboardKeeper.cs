using System.Runtime.InteropServices;
using LotroKoniecDev.DesktopApp.Presentation;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp;

/// <summary>Hands what the app holds on the clipboard over to Windows.</summary>
internal sealed partial class WindowsClipboardKeeper : IClipboardKeeper
{
    /// <summary>E_FAIL: the player copied nothing in the app, which is how it ends almost every time.</summary>
    private const int NothingToKeep = unchecked((int)0x80004005);

    private readonly ILogger<WindowsClipboardKeeper> _logger;

    /// <remarks>Avalonia's own <c>FlushAsync</c> waits before the call, and nothing runs after that wait once the app ends.</remarks>
    public void KeepAfterExit() => Keep(OleFlushClipboard);

    internal void Keep(Func<int> handOver)
    {
        try
        {
            int answer = handOver();
            if (answer is < 0 and not NothingToKeep)
            {
                LogRefused(_logger, answer);
            }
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

    /// <summary>
    /// Another program can hold the clipboard at that moment, so it is no Warning (#977). Windows gives the same
    /// answer when it already holds the text, as after „Skopiuj raport”.
    /// </summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Windows did not take over the clipboard when the app ended ({Answer:X8}), so a text copied in the app may be gone")]
    private static partial void LogRefused(ILogger logger, int answer);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The text copied in the app could not be handed over to Windows")]
    private static partial void LogKeepFailed(ILogger logger, Exception exception);
}

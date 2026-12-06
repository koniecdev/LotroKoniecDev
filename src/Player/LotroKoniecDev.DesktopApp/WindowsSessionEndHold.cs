using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using LotroKoniecDev.DesktopApp.Presentation;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// The main window says no to Windows' end-of-session question during a run, and carries the reason.
/// The calls come on the UI thread, which created the window: Windows accepts the reason only from that
/// thread. Whether Windows also lists Avalonia's hidden window, which says no with no reason, is checked
/// by hand on Windows (#42).
/// </summary>
internal sealed partial class WindowsSessionEndHold : ISessionEndHold
{
    private readonly ILogger<WindowsSessionEndHold> _logger;
    private readonly Win32Properties.CustomWndProcHookCallback _hook;
    private TopLevel? _hookedWindow;
    private IntPtr _reasonWindow;
    private bool _isHolding;

    public void Begin(string reason)
    {
        _isHolding = true;
        try
        {
            if ((Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
                is not { } window)
            {
                LogNoMainWindow(_logger);
                return;
            }

            if (!ReferenceEquals(_hookedWindow, window))
            {
                if (_hookedWindow is not null)
                {
                    Win32Properties.RemoveWndProcHookCallback(_hookedWindow, _hook);
                }

                Win32Properties.AddWndProcHookCallback(window, _hook);
                _hookedWindow = window;
            }

            IntPtr handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero)
            {
                LogNoMainWindow(_logger);
                return;
            }

            if (ShutdownBlockReasonCreate(handle, reason))
            {
                _reasonWindow = handle;
            }
            else
            {
                LogReasonNotSet(_logger, Marshal.GetLastPInvokeError());
            }
        }
        catch (Exception ex)
        {
            // Wine or Proton may lack the call. A run must never fail, or keep the gate, because of it.
            LogHoldFailed(_logger, ex);
        }
    }

    public void End()
    {
        _isHolding = false;
        if (_reasonWindow == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (!ShutdownBlockReasonDestroy(_reasonWindow))
            {
                LogReasonNotCleared(_logger, Marshal.GetLastPInvokeError());
            }
        }
        catch (Exception ex)
        {
            LogHoldFailed(_logger, ex);
        }
        finally
        {
            _reasonWindow = IntPtr.Zero;
        }
    }

    public WindowsSessionEndHold(ILogger<WindowsSessionEndHold> logger)
    {
        _logger = logger;
        _hook = OnWindowMessage;
    }

    private IntPtr OnWindowMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (SessionEndQuestion.Holds(message, _isHolding))
        {
            handled = true;
        }

        return IntPtr.Zero;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonCreate(IntPtr window, string reason);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonDestroy(IntPtr window);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The shutdown hold found no main window, so Windows shows no reason for this run")]
    private static partial void LogNoMainWindow(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows refused the shutdown reason (error {ErrorCode})")]
    private static partial void LogReasonNotSet(ILogger logger, int errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows refused to clear the shutdown reason (error {ErrorCode})")]
    private static partial void LogReasonNotCleared(ILogger logger, int errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The shutdown hold failed")]
    private static partial void LogHoldFailed(ILogger logger, Exception exception);
}

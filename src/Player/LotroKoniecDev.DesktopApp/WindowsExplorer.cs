using System.ComponentModel;
using System.Diagnostics;
using LotroKoniecDev.DesktopApp.Presentation;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// Hands the target to the player's own Explorer, so the browser or the folder never gets rights from the app.
/// </summary>
internal sealed partial class WindowsExplorer : IExplorer
{
    private readonly ILogger<WindowsExplorer> _logger;

    public bool Open(string target) => Start(StartInfoFor(target));

    /// <summary>An antivirus or a Windows policy can refuse the start, and a click must not end the app then.</summary>
    internal bool Start(ProcessStartInfo startInfo)
    {
        try
        {
            using Process? explorer = Process.Start(startInfo);
            return explorer is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            LogNotStarted(_logger, ex);
            return false;
        }
    }

    /// <remarks>
    /// The folder comes from Windows, never from <c>%WINDIR%</c>: any program of the player can change that
    /// variable, and the app would then start a file of that program's choice (ADR-0069).
    /// </remarks>
    internal static ProcessStartInfo StartInfoFor(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        return new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            ArgumentList = { target },
            UseShellExecute = false
        };
    }

    public WindowsExplorer(ILogger<WindowsExplorer> logger)
    {
        _logger = logger;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows Explorer did not start")]
    private static partial void LogNotStarted(ILogger logger, Exception exception);
}

using System.ComponentModel;
using System.Security;
using LotroKoniecDev.Application.Abstractions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace LotroKoniecDev.Infrastructure.Windows.AppUpdating;

/// <summary>
/// Compares the running program with the one in the folder Inno Setup updates. Setup takes that folder from its
/// own <c>Inno Setup: App Path</c> value in the per-player uninstall key, so this reads the same value. Both files
/// are opened and their real paths compared, so a start through a link to the install is still the install, and a
/// hard link or a copy elsewhere is not (#1712). The value sits in the player's own registry, so this only stops a
/// loop: it guards nothing.
/// </summary>
public sealed class InstalledCopyCheck : IInstalledCopyCheck
{
    /// <summary>The key Inno Setup writes for the installer's <c>AppId</c> (<c>installer/LotroPoPolsku.iss</c>).</summary>
    internal const string UninstallKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{53881929-2972-43D8-ACE2-1AED0D822D9F}_is1";

    internal const string AppPathValueName = "Inno Setup: App Path";

    internal const string AppExeName = "LotroPoPolsku.exe";

    private readonly Func<string?> _readAppPath;
    private readonly Func<string?> _readProcessPath;

    public RunningCopy Check()
    {
        string? appPath;
        string? processPath;
        try
        {
            appPath = _readAppPath();
            processPath = _readProcessPath();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return RunningCopy.Unknown;
        }

        // A relative path would be read against the current folder, which is not where Setup installs.
        if (string.IsNullOrWhiteSpace(appPath) || !Path.IsPathFullyQualified(appPath))
        {
            return RunningCopy.NoInstalledApp;
        }

        string installedExe = Path.Combine(appPath, AppExeName);
        if (!File.Exists(installedExe))
        {
            return RunningCopy.NoInstalledApp;
        }

        if (string.IsNullOrEmpty(processPath))
        {
            return RunningCopy.Unknown;
        }

        try
        {
            return string.Equals(RealPathOf(processPath), RealPathOf(installedExe), StringComparison.OrdinalIgnoreCase)
                ? RunningCopy.ThisCopy
                : RunningCopy.AnotherCopy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException)
        {
            return RunningCopy.Unknown;
        }
    }

    public InstalledCopyCheck()
        : this(ReadAppPath, () => Environment.ProcessPath)
    {
    }

    /// <summary>Tests replace both reads, so no test reads the real registry or depends on the test runner's path.</summary>
    internal InstalledCopyCheck(Func<string?> readAppPath, Func<string?> readProcessPath)
    {
        _readAppPath = readAppPath;
        _readProcessPath = readProcessPath;
    }

    /// <summary>
    /// Opened by path, never by file id: only then does Windows give back the name the file was opened by. Shared
    /// for write and delete, so a Setup that replaces the installed program meanwhile is never blocked.
    /// </summary>
    private static string RealPathOf(string path)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return FinalPath.Of(file);
    }

    /// <summary>Not redirected for an x86 process: Windows shares <c>HKCU\Software</c> between both views.</summary>
    private static string? ReadAppPath()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(UninstallKeyPath);
        return key?.GetValue(AppPathValueName) as string;
    }
}

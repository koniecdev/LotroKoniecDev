using System.Security;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Infrastructure.GameSearch;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace LotroKoniecDev.Infrastructure.Windows.DatFile;

/// <summary>
/// Finds the game in the known places first: the Standing Stone Games folder, every Steam library and the
/// registry. Only when none has it does it walk the fixed drives. Every step goes to the log, so a player's
/// log shows where the search looked and why it missed (#1682).
/// </summary>
public sealed partial class DatFileLocator : IDatFileLocator
{
    private const int MaxGivenUpLines = 20;

    /// <summary>A player has a handful of libraries; any account can write the list, so one list cannot flood the search.</summary>
    private const int MaxLibrariesPerList = 64;

    private const string SteamUserKey = @"Software\Valve\Steam";

    private const string SteamMachineKey = @"SOFTWARE\WOW6432Node\Valve\Steam";

    private static readonly string[] RegistryKeys =
    [
        @"SOFTWARE\StandingStoneGames\The Lord of the Rings Online",
        @"SOFTWARE\WOW6432Node\StandingStoneGames\The Lord of the Rings Online",
        @"SOFTWARE\WOW6432Node\Turbine\The Lord of the Rings Online"
    ];

    private static readonly string[] RegistryValueNames =
    [
        "InstallLocation",
        "GameFolder",
        "Install Location"
    ];

    /// <summary>Steam's own folder name first. The second is the name the search used before, kept in case an install has it.</summary>
    private static readonly string[] SteamGameFolderNames =
    [
        "Lord of the Rings Online",
        "The Lord of the Rings Online"
    ];

    private readonly GameSearchPlaces _places;
    private readonly SteamLibraryReader _steamLibraryReader = new();
    private readonly ILogger<DatFileLocator> _logger;

    public Result<IReadOnlyList<DatFileLocation>> LocateAll(Action<string>? progress = null)
    {
        IReadOnlyList<SearchDrive>? drives = ListDrives();
        List<DatFileLocation> locations = [];

        TryAddIfExists(locations, _places.SsgDatPath, DatFileSource.StandingStoneGames,
            "Standing Stone Games (default)");

        if (drives is not null)
        {
            AddFromSteam(locations, drives);
        }
        else
        {
            AddFromDefaultSteamFolder(locations);
        }

        AddFromRegistry(locations);

        if (locations.Count == 0 && drives is not null)
        {
            progress?.Invoke("No installation found in standard locations. Scanning drives...");
            LogDriveScanStarts(_logger);
            ScanDrives(locations, drives, progress);
        }

        TryAddIfExists(locations, _places.LocalFallbackPath, DatFileSource.LocalFallback,
            "Local (data/)");

        LogGameSearchEnded(_logger, locations.Count);

        if (locations.Count == 0)
        {
            return Result.Failure<IReadOnlyList<DatFileLocation>>(
                DomainErrors.DatFileLocation.NoneFound);
        }

        return Result.Success<IReadOnlyList<DatFileLocation>>(locations);
    }

    public DatFileLocator(ILogger<DatFileLocator> logger)
        : this(GameSearchPlaces.ThisComputer(), logger)
    {
    }

    internal DatFileLocator(GameSearchPlaces places, ILogger<DatFileLocator> logger)
    {
        _places = places;
        _logger = logger;
    }

    /// <summary>
    /// A full path on a drive letter of a fixed or removable drive, or null. Steam's files and the player's
    /// registry are input any program of the player can write, so nothing on a network or a device path is
    /// touched: opening one would send the player's Windows credentials to that host (ADR-0067 §7). A path with a
    /// character that can break a log line is refused too, so an accepted path is safe to log.
    /// </summary>
    private static string? LocalPath(string value, IReadOnlyList<SearchDrive> drives)
    {
        // Path.GetFullPath asks the file system about a name with '~' (a short 8.3 name), and on a network path
        // that means asking the host, so the drive is checked on the text first and again on the full path.
        if (value.Any(LogSafeText.CanBreakALine)
            || !Path.IsPathFullyQualified(value)
            || !IsOnLocalDrive(Path.GetPathRoot(value), drives))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        // A short name can stand for a long one that holds such a character.
        return !fullPath.Any(LogSafeText.CanBreakALine) && IsOnLocalDrive(Path.GetPathRoot(fullPath), drives)
            ? fullPath
            : null;
    }

    /// <summary>Path.GetPathRoot turns forward slashes into backslashes, so Steam's own <c>C:/…</c> passes.</summary>
    private static bool IsOnLocalDrive(string? root, IReadOnlyList<SearchDrive> drives) =>
        root is [char letter, ':', '\\']
        && char.IsAsciiLetter(letter)
        && drives.Any(drive =>
            drive.Type is DriveType.Fixed or DriveType.Removable
            && string.Equals(drive.Name, root, StringComparison.OrdinalIgnoreCase));

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a),
            Path.GetFullPath(b),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when Windows cannot list the drives: then no path can be checked as local.</summary>
    private IReadOnlyList<SearchDrive>? ListDrives()
    {
        try
        {
            return _places.ListDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDrivesUnlisted(_logger, ex);
            return null;
        }
    }

    private void TryAddIfExists(
        List<DatFileLocation> locations,
        string path,
        DatFileSource source,
        string displayName)
    {
        bool hasGameFile = File.Exists(path);
        LogGameFilePlaceChecked(_logger, LogSafeText.Printable(path), source, hasGameFile);
        if (hasGameFile && !locations.Any(l => PathsEqual(l.Path, path)))
        {
            locations.Add(new DatFileLocation(path, source, displayName));
        }
    }

    /// <summary>
    /// A hit in any Steam library is the Steam source, used with no question like the default Steam folder
    /// (owner decision on #1682, ADR-0069 amendment of 2026-12-19).
    /// </summary>
    private void AddFromSteam(List<DatFileLocation> locations, IReadOnlyList<SearchDrive> drives)
    {
        List<string> steamFolders = SteamFolders(drives);
        List<string> libraries = [.. steamFolders];
        HashSet<string> known = new(steamFolders, StringComparer.OrdinalIgnoreCase);
        foreach (string steamFolder in steamFolders)
        {
            SteamLibraryList list = _steamLibraryReader.ReadLibraries(steamFolder);
            if (list.Status is SteamFileStatus.Read)
            {
                LogSteamLibraryListRead(_logger, LogSafeText.Printable(list.File), list.Libraries.Count);
            }
            else
            {
                LogSteamFileProblem(list.File, list.Status, list.Problem);
            }

            if (list.Libraries.Count > MaxLibrariesPerList)
            {
                LogSteamLibraryListCut(_logger, LogSafeText.Printable(list.File), list.Libraries.Count, MaxLibrariesPerList);
            }

            foreach (string listed in list.Libraries.Take(MaxLibrariesPerList))
            {
                string? library = LocalPath(listed, drives);
                if (library is null)
                {
                    LogSteamLibraryRefused(_logger, LogSafeText.Printable(listed));
                }
                else if (known.Add(library))
                {
                    libraries.Add(library);
                }
            }
        }

        foreach (string library in libraries)
        {
            string displayName = steamFolders.Contains(library, StringComparer.OrdinalIgnoreCase)
                ? "Steam"
                : $"Steam library ({library})";

            foreach (string folderName in SteamGameFolderNamesIn(library))
            {
                // Checked again after the join: Windows reads a name such as NUL as a device, not a folder.
                if (LocalPath(Path.Join(library, "steamapps", "common", folderName), drives) is string gameFolder)
                {
                    TryAddIfExists(locations, Path.Join(gameFolder, DatFileConstants.DatFileName),
                        DatFileSource.Steam, displayName);
                }
                else
                {
                    LogSteamGameFolderRefused(_logger, LogSafeText.Printable(folderName), LogSafeText.Printable(library));
                }
            }
        }
    }

    /// <summary>
    /// Without the drive list no path from outside can be checked as local, but the default Steam folder comes
    /// from Windows itself, so a Steam install there is still found.
    /// </summary>
    private void AddFromDefaultSteamFolder(List<DatFileLocation> locations)
    {
        foreach (string folderName in SteamGameFolderNames)
        {
            TryAddIfExists(locations,
                Path.Join(_places.DefaultSteamFolder, "steamapps", "common", folderName, DatFileConstants.DatFileName),
                DatFileSource.Steam, "Steam");
        }
    }

    private List<string> SteamFolders(IReadOnlyList<SearchDrive> drives)
    {
        List<string> folders = [];
        AddSteamFolder(folders, ReadRegistry(RegistryHive.CurrentUser, SteamUserKey, "SteamPath"), "HKCU SteamPath", drives);
        AddSteamFolder(folders, ReadRegistry(RegistryHive.LocalMachine, SteamMachineKey, "InstallPath"), "HKLM InstallPath", drives);
        AddSteamFolder(folders, _places.DefaultSteamFolder, "the default folder", drives);
        return folders;
    }

    private void AddSteamFolder(List<string> folders, string? value, string origin, IReadOnlyList<SearchDrive> drives)
    {
        if (value is null)
        {
            LogSteamFolderAbsent(_logger, origin);
            return;
        }

        string? folder = LocalPath(value, drives);
        if (folder is null)
        {
            LogSteamFolderRefused(_logger, origin, LogSafeText.Printable(value));
            return;
        }

        if (!folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            LogSteamFolderFound(_logger, LogSafeText.Printable(folder), origin);
            folders.Add(folder);
        }
    }

    private IEnumerable<string> SteamGameFolderNamesIn(string library)
    {
        SteamInstallFolder manifest = _steamLibraryReader.ReadInstallFolder(library);
        if (manifest.Name is not null)
        {
            LogSteamManifestRead(_logger, LogSafeText.Printable(manifest.File), LogSafeText.Printable(manifest.Name));
            string[] names = [manifest.Name, .. SteamGameFolderNames];
            return names.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        LogSteamFileProblem(manifest.File, manifest.Status, manifest.Problem);
        return SteamGameFolderNames;
    }

    private void LogSteamFileProblem(string path, SteamFileStatus status, FileSystemProblem? problem)
    {
        string file = LogSafeText.Printable(path);
        switch (status)
        {
            case SteamFileStatus.Missing:
                LogSteamFileMissing(_logger, file);
                break;
            case SteamFileStatus.Unreadable when problem is not null:
                LogSteamFileUnreadable(_logger, file, problem.ExceptionType, problem.HResult, LogSafeText.Printable(problem.Message));
                break;
            case SteamFileStatus.TooLarge:
                LogSteamFileRefused(_logger, file, $"it is larger than {SteamLibraryReader.MaxFileBytes} bytes");
                break;
            case SteamFileStatus.TooDeep:
                LogSteamFileRefused(_logger, file, $"it nests deeper than {SteamLibraryReader.MaxDepth} levels");
                break;
            case SteamFileStatus.NotAFolderName:
                LogSteamFileRefused(_logger, file, "the game folder it names is not one plain folder name");
                break;
            default:
                LogSteamFileBroken(_logger, file);
                break;
        }
    }

    private void AddFromRegistry(List<DatFileLocation> locations)
    {
        bool namesAFolder = false;
        foreach (string keyPath in RegistryKeys)
        {
            foreach (string valueName in RegistryValueNames)
            {
                if (ReadRegistry(RegistryHive.LocalMachine, keyPath, valueName) is not string installPath)
                {
                    continue;
                }

                namesAFolder = true;
                string datPath = Path.Combine(installPath, DatFileConstants.DatFileName);
                TryAddIfExists(locations, datPath, DatFileSource.Registry,
                    $"Registry ({Path.GetFileName(installPath)})");
            }
        }

        if (!namesAFolder)
        {
            LogNoRegistryInstall(_logger);
        }
    }

    private string? ReadRegistry(RegistryHive hive, string keyPath, string valueName)
    {
        try
        {
            return _places.ReadRegistry(hive, keyPath, valueName);
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            LogRegistryUnreadable(_logger, hive, keyPath, valueName, ex);
            return null;
        }
    }

    private void ScanDrives(
        List<DatFileLocation> locations,
        IReadOnlyList<SearchDrive> drives,
        Action<string>? progress)
    {
        int givenUp = 0;
        foreach (SearchDrive drive in drives)
        {
            if (drive.Type is not DriveType.Fixed)
            {
                LogDriveNotFixed(_logger, drive.Name, drive.Type);
                continue;
            }

            if (!drive.IsReady())
            {
                LogDriveNotReady(_logger, drive.Name);
                continue;
            }

            progress?.Invoke($"Scanning {drive.Name} for LOTRO installation...");
            LogDriveScanning(_logger, drive.Name);
            GameFileWalkResult walk = _places.Scan(drive.ScanRoot);

            // A drive full of broken folders must not push the rest of the search out of the report's last 200 lines.
            foreach (GivenUpFolder folder in walk.GivenUp.Take(Math.Max(0, MaxGivenUpLines - givenUp)))
            {
                LogFolderGivenUp(_logger, LogSafeText.Printable(folder.Folder), folder.Problem.ExceptionType, folder.Problem.HResult, LogSafeText.Printable(folder.Problem.Message));
            }

            givenUp += walk.GivenUp.Count;
            LogDriveScanned(_logger, drive.Name, walk.Hits.Count, walk.FoldersRead, walk.FoldersRefused,
                walk.LinksSkipped, walk.SystemFoldersSkipped, walk.GivenUp.Count);

            foreach (string filePath in walk.Hits)
            {
                string dirName = Path.GetFileName(Path.GetDirectoryName(filePath)) ?? "Unknown";
                TryAddIfExists(locations, filePath, DatFileSource.DiskScan, $"Disk scan ({dirName})");
            }
        }

        if (givenUp > MaxGivenUpLines)
        {
            LogMoreFoldersGivenUp(_logger, givenUp - MaxGivenUpLines);
        }
    }

    [LoggerMessage(EventId = EventIds.GameFilePlaceChecked, Level = LogLevel.Information, Message = "Game search checked {Path} ({Source}); the game file is there: {HasGameFile}")]
    private static partial void LogGameFilePlaceChecked(ILogger logger, string path, DatFileSource source, bool hasGameFile);

    [LoggerMessage(EventId = EventIds.SteamFolderFound, Level = LogLevel.Information, Message = "Game search: Steam folder {Folder}, from {Origin}")]
    private static partial void LogSteamFolderFound(ILogger logger, string folder, string origin);

    [LoggerMessage(EventId = EventIds.SteamFolderAbsent, Level = LogLevel.Information, Message = "Game search: no Steam folder in {Origin}")]
    private static partial void LogSteamFolderAbsent(ILogger logger, string origin);

    [LoggerMessage(EventId = EventIds.SteamFolderRefused, Level = LogLevel.Warning, Message = "Game search refused the Steam folder from {Origin}, because it is not a full path on a local drive or it holds a character that cannot be logged: {Folder}")]
    private static partial void LogSteamFolderRefused(ILogger logger, string origin, string folder);

    [LoggerMessage(EventId = EventIds.SteamLibraryListRead, Level = LogLevel.Information, Message = "Game search: Steam's library list {File} names this many libraries: {Count}")]
    private static partial void LogSteamLibraryListRead(ILogger logger, string file, int count);

    [LoggerMessage(EventId = EventIds.SteamLibraryRefused, Level = LogLevel.Warning, Message = "Game search refused the Steam library {Library}, because it is not a full path on a local drive or it holds a character that cannot be logged")]
    private static partial void LogSteamLibraryRefused(ILogger logger, string library);

    [LoggerMessage(EventId = EventIds.SteamGameFolderRefused, Level = LogLevel.Warning, Message = "Game search refused the game folder {Name} in the Steam library {Library}, because Windows does not read it as a folder on a local drive or it holds a character that cannot be logged")]
    private static partial void LogSteamGameFolderRefused(ILogger logger, string name, string library);

    [LoggerMessage(EventId = EventIds.SteamLibraryListCut, Level = LogLevel.Warning, Message = "Game search checks only the first {Max} of the {Count} libraries that {File} names")]
    private static partial void LogSteamLibraryListCut(ILogger logger, string file, int count, int max);

    [LoggerMessage(EventId = EventIds.SteamManifestRead, Level = LogLevel.Information, Message = "Game search: Steam's manifest {File} names the game folder {Name}")]
    private static partial void LogSteamManifestRead(ILogger logger, string file, string name);

    [LoggerMessage(EventId = EventIds.SteamFileMissing, Level = LogLevel.Information, Message = "Game search: {File} is not there")]
    private static partial void LogSteamFileMissing(ILogger logger, string file);

    [LoggerMessage(EventId = EventIds.SteamFileUnreadable, Level = LogLevel.Information, Message = "Game search could not read {File}: {ExceptionType} 0x{HResult:X8} {Message}")]
    private static partial void LogSteamFileUnreadable(ILogger logger, string file, string exceptionType, int hResult, string message);

    [LoggerMessage(EventId = EventIds.SteamFileBroken, Level = LogLevel.Information, Message = "Game search did not use {File}: it is not valid Steam text")]
    private static partial void LogSteamFileBroken(ILogger logger, string file);

    [LoggerMessage(EventId = EventIds.SteamFileRefused, Level = LogLevel.Warning, Message = "Game search refused {File}: {Reason}")]
    private static partial void LogSteamFileRefused(ILogger logger, string file, string reason);

    [LoggerMessage(EventId = EventIds.RegistryUnreadable, Level = LogLevel.Warning, Message = "Game search could not read the registry value {ValueName} of key {Key} in {Hive}")]
    private static partial void LogRegistryUnreadable(ILogger logger, RegistryHive hive, string key, string valueName, Exception exception);

    [LoggerMessage(EventId = EventIds.NoRegistryInstall, Level = LogLevel.Information, Message = "Game search: the registry names no LOTRO install folder")]
    private static partial void LogNoRegistryInstall(ILogger logger);

    [LoggerMessage(EventId = EventIds.DriveScanStarts, Level = LogLevel.Debug, Message = "Game search found no install in the known places; it scans the drives")]
    private static partial void LogDriveScanStarts(ILogger logger);

    [LoggerMessage(EventId = EventIds.DriveNotFixed, Level = LogLevel.Information, Message = "Game search leaves out drive {Drive}: it is a {DriveType} drive, not a fixed one")]
    private static partial void LogDriveNotFixed(ILogger logger, string drive, DriveType driveType);

    [LoggerMessage(EventId = EventIds.DriveNotReady, Level = LogLevel.Information, Message = "Game search leaves out drive {Drive}: it is not ready")]
    private static partial void LogDriveNotReady(ILogger logger, string drive);

    [LoggerMessage(EventId = EventIds.DriveScanning, Level = LogLevel.Debug, Message = "Game search scans drive {Drive}")]
    private static partial void LogDriveScanning(ILogger logger, string drive);

    [LoggerMessage(EventId = EventIds.DriveScanned, Level = LogLevel.Information, Message = "Game search scanned drive {Drive}: game files {Hits}, folders read {FoldersRead}, folders that refused access {FoldersRefused}, folder links skipped {LinksSkipped}, system folders skipped {SystemFoldersSkipped}, folders given up {GivenUp}")]
    private static partial void LogDriveScanned(ILogger logger, string drive, int hits, int foldersRead, int foldersRefused, int linksSkipped, int systemFoldersSkipped, int givenUp);

    [LoggerMessage(EventId = EventIds.FolderGivenUp, Level = LogLevel.Information, Message = "Game search gave up on folder {Folder}: {ExceptionType} 0x{HResult:X8} {Message}")]
    private static partial void LogFolderGivenUp(ILogger logger, string folder, string exceptionType, int hResult, string message);

    [LoggerMessage(EventId = EventIds.MoreFoldersGivenUp, Level = LogLevel.Information, Message = "Game search gave up on more folders, not listed one by one: {Count}")]
    private static partial void LogMoreFoldersGivenUp(ILogger logger, int count);

    [LoggerMessage(EventId = EventIds.DrivesUnlisted, Level = LogLevel.Warning, Message = "Game search could not list the drives, so of the Steam places it checks only the default folder, and it runs no drive scan")]
    private static partial void LogDrivesUnlisted(ILogger logger, Exception exception);

    [LoggerMessage(EventId = EventIds.GameSearchEnded, Level = LogLevel.Information, Message = "Game search finished; installs found: {Count}")]
    private static partial void LogGameSearchEnded(ILogger logger, int count);
}

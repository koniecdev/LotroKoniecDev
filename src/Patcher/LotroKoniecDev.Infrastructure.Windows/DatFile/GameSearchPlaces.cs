using LotroKoniecDev.Infrastructure.GameSearch;
using LotroKoniecDev.Primitives.Constants;
using Microsoft.Win32;

namespace LotroKoniecDev.Infrastructure.Windows.DatFile;

/// <summary>
/// Everything of this PC that the game search reads, so a test puts temporary folders and stand-ins in their
/// place: no test reads or writes the real registry or sees the real installs (ADR-0069).
/// </summary>
internal sealed record GameSearchPlaces(
    string SsgDatPath,
    string DefaultSteamFolder,
    string LocalFallbackPath,
    Func<RegistryHive, string, string, string?> ReadRegistry,
    Func<IReadOnlyList<SearchDrive>> ListDrives,
    Func<string, GameFileWalkResult> Scan)
{
    private static string ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

    internal static GameSearchPlaces ThisComputer() => new(
        Path.Combine(ProgramFilesX86, "StandingStoneGames", "The Lord of the Rings Online", DatFileConstants.DatFileName),
        Path.Combine(ProgramFilesX86, "Steam"),
        Path.GetFullPath(Path.Combine("data", DatFileConstants.DatFileName)),
        ReadRegistryValue,
        ListDrivesOfThisComputer,
        root => new GameFileWalk().Walk(root, DatFileConstants.DatFileName));

    /// <summary>The 32-bit view, as an x86 process sees it, so a key without WOW6432Node in its path reads that node.</summary>
    private static string? ReadRegistryValue(RegistryHive hive, string keyPath, string valueName)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using RegistryKey? key = baseKey.OpenSubKey(keyPath);
        return key?.GetValue(valueName) as string;
    }

    private static IReadOnlyList<SearchDrive> ListDrivesOfThisComputer() =>
        DriveInfo.GetDrives()
            .Select(drive => new SearchDrive(drive.Name, drive.DriveType, () => drive.IsReady, drive.RootDirectory.FullName))
            .ToList();
}

namespace LotroKoniecDev.Infrastructure.Windows;

/// <summary>
/// The Windows adapters' part of the patcher Infrastructure range (5500-5999). Blocks taken in
/// <c>LotroKoniecDev.Infrastructure.EventIds</c> are not used here.
/// </summary>
internal static class EventIds
{
    // Game search (5600–5699)
    public const int GameFilePlaceChecked = 5600;
    public const int SteamFolderFound = 5601;
    public const int SteamFolderAbsent = 5602;
    public const int SteamFolderRefused = 5603;
    public const int SteamLibraryListRead = 5604;
    public const int SteamLibraryRefused = 5605;
    public const int SteamManifestRead = 5606;
    public const int SteamFileMissing = 5607;
    public const int SteamFileUnreadable = 5608;
    public const int SteamFileBroken = 5609;
    public const int SteamFileRefused = 5610;
    public const int RegistryUnreadable = 5611;
    public const int NoRegistryInstall = 5612;
    public const int DriveScanStarts = 5613;
    public const int DriveNotFixed = 5614;
    public const int DriveNotReady = 5615;
    public const int DriveScanning = 5616;
    public const int DriveScanned = 5617;
    public const int FolderGivenUp = 5618;
    public const int MoreFoldersGivenUp = 5619;
    public const int DrivesUnlisted = 5620;
    public const int GameSearchEnded = 5621;
    public const int SteamGameFolderRefused = 5622;
    public const int SteamLibraryListCut = 5623;
}

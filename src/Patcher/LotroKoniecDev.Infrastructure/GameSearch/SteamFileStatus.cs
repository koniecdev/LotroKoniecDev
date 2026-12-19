namespace LotroKoniecDev.Infrastructure.GameSearch;

public enum SteamFileStatus
{
    Read,
    Missing,
    Unreadable,
    TooLarge,
    TooDeep,
    Broken,
    NotAFolderName
}

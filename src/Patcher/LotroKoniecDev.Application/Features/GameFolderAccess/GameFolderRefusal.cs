namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>Why the app does not ask for write rights to a folder. A refusal is never the player's choice.</summary>
public enum GameFolderRefusal
{
    NotOnDriveLetter = 1,
    DriveRoot,
    ProgramFilesFolder,
    WindowsFolder,
    NotAGameFolder,

    /// <summary>The owner of a folder can change its rights at any time, so only an administrator's folder is safe to open.</summary>
    NotOwnedByAdministrators,

    /// <summary>Any program could have put the game's two files there.</summary>
    PlayerCanCreateFiles
}

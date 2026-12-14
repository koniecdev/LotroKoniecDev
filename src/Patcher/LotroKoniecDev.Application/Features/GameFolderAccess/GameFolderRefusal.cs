namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>Why the app does not ask for write rights to a folder. A refusal is never the player's choice.</summary>
public enum GameFolderRefusal
{
    NotOnDriveLetter = 1,

    /// <summary>A part of the path that Windows can read as another name: one that ends in a space or a dot, or a device name.</summary>
    AmbiguousName,
    DriveRoot,
    ProgramFilesFolder,
    WindowsFolder,
    NotAGameFolder,

    /// <summary>
    /// The owner of a folder can change its rights at any time, so only an administrator's folder is safe to
    /// open, with every folder in it.
    /// </summary>
    NotOwnedByAdministrators,

    /// <summary>The owner of the link chose where it leads, and the grant must stay inside the game folder.</summary>
    HoldsALink,

    /// <summary>A folder inside could not be listed, so the app cannot know what a grant would reach.</summary>
    FolderUnreadable,

    /// <summary>
    /// The player can add a file or a folder there, or in a folder inside it. A hard link put there would carry
    /// a grant of the whole folder to the file behind it.
    /// </summary>
    PlayerCanCreateFiles
}

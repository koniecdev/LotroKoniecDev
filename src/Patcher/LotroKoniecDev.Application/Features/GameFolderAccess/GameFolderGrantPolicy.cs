namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>
/// The folders the app never asks rights for, by what Windows says about them (#1707). Any program of the
/// player can change <c>config.json</c>, so without these rules it could point the player's "Yes" at a
/// folder that is not the game's. The path rules come first, because they cost nothing: the folders inside
/// are read only for a path that passed them.
/// </summary>
internal static class GameFolderGrantPolicy
{
    private static readonly string[] ProgramFilesNames = ["Program Files", "Program Files (x86)"];

    private static readonly string[] DeviceNames =
    [
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³"
    ];

    public static GameFolderRefusal? FindRefusal(GameFolderFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (!IsOnDriveLetter(facts.GameFilePath))
        {
            return GameFolderRefusal.NotOnDriveLetter;
        }

        // The first part is the drive.
        string[] parts = PartsOf(facts.Folder);
        if (PartsOf(facts.GameFilePath).Skip(1).Any(IsAmbiguous))
        {
            return GameFolderRefusal.AmbiguousName;
        }

        return parts switch
        {
            { Length: 1 } => GameFolderRefusal.DriveRoot,
            { Length: 2 } when ProgramFilesNames.Contains(parts[1], StringComparer.OrdinalIgnoreCase) =>
                GameFolderRefusal.ProgramFilesFolder,
            _ when IsInside(parts, PartsOf(facts.WindowsFolder)) => GameFolderRefusal.WindowsFolder,
            _ when !facts.IsGameFile || !facts.HasLauncher => GameFolderRefusal.NotAGameFolder,
            _ => null
        };
    }

    /// <remarks>Every folder inside is listed itself, so its own name is the one part left to check.</remarks>
    public static GameFolderRefusal? FindRefusal(GameFolderTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);

        return tree switch
        {
            _ when tree.Subfolders.Any(subfolder => IsAmbiguous(PartsOf(subfolder)[^1])) => GameFolderRefusal.AmbiguousName,
            { IsOwnedByAdministrators: false } => GameFolderRefusal.NotOwnedByAdministrators,
            { HoldsALink: true } => GameFolderRefusal.HoldsALink,
            _ => null
        };
    }

    private static bool IsOnDriveLetter(string path) =>
        path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private static string[] PartsOf(string path) => path.Split('\\', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The path comes from the open file, so it names the real folder. Windows' own path rules drop a space or a
    /// dot at the end of a name and read a device name as a device, so a later step could reach another folder.
    /// </summary>
    private static bool IsAmbiguous(string part) =>
        part.EndsWith(' ') || part.EndsWith('.')
        || DeviceNames.Contains(part.Split('.')[0].TrimEnd(' '), StringComparer.OrdinalIgnoreCase);

    private static bool IsInside(string[] folder, string[] outerFolder) =>
        outerFolder.Length > 0
        && folder.Length >= outerFolder.Length
        && folder.Take(outerFolder.Length).SequenceEqual(outerFolder, StringComparer.OrdinalIgnoreCase);
}

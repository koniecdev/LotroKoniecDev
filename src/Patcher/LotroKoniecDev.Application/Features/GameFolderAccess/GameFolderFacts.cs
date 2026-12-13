using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>What Windows says about a game file that is held open, so none of it can change before the grant.</summary>
/// <param name="GameFilePath">The real path of the open file, with every link, junction and <c>subst</c> drive resolved.</param>
/// <param name="IsOwnedByAdministrators">The folder's owner is Administrators, SYSTEM or TrustedInstaller.</param>
public sealed record GameFolderFacts(
    string GameFilePath,
    string WindowsFolder,
    bool HasLauncher,
    bool IsOwnedByAdministrators)
{
    private const char WindowsSeparator = '\\';

    /// <summary>Cut by hand: the tests also run on Linux, where <see cref="Path"/> does not know this separator.</summary>
    public string Folder => GameFilePath.LastIndexOf(WindowsSeparator) is int end and > 0
        ? GameFilePath[..end]
        : GameFilePath;

    public bool IsGameFile => string.Equals(
        GameFilePath[(GameFilePath.LastIndexOf(WindowsSeparator) + 1)..],
        DatFileConstants.DatFileName,
        StringComparison.OrdinalIgnoreCase);
}

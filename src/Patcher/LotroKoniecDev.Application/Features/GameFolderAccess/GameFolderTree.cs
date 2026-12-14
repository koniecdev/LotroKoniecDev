namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>The game folder with every folder in it, as a grant of the whole folder would reach them (#1707).</summary>
/// <param name="IsOwnedByAdministrators">
/// Administrators, SYSTEM or TrustedInstaller own the game folder and every folder in it.
/// </param>
/// <param name="HoldsALink">A folder inside the game folder is a junction or a symbolic link.</param>
/// <param name="Subfolders">Every folder inside the game folder, at any depth, without entering a link.</param>
public sealed record GameFolderTree(
    bool IsOwnedByAdministrators,
    bool HoldsALink,
    IReadOnlyList<string> Subfolders);

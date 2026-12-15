namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>What the run is about to change in the game folder.</summary>
public enum GameFolderAccessNeed
{
    /// <summary>A patch writes into the game file (#1707).</summary>
    GameFile = 1,

    /// <summary>A clean start renames the game file, which adds a file to the folder (spec 0022).</summary>
    WholeFolder
}

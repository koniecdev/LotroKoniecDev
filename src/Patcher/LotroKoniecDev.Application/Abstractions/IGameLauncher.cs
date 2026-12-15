namespace LotroKoniecDev.Application.Abstractions;

public interface IGameLauncher
{
    /// <summary>
    /// Starts the LOTRO launcher and does not wait for it to exit. The launcher takes care of any
    /// pending game update on its own, including asking for admin rights.
    /// </summary>
    /// <param name="gameFileOrFolder">
    /// The game file, or the game folder: a clean start renames the game file, so only the folder is left
    /// to start from (spec 0022).
    /// </param>
    Result Launch(string gameFileOrFolder);
}

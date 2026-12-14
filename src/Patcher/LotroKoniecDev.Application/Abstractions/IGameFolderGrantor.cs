using LotroKoniecDev.Application.Features.GameFolderAccess;

namespace LotroKoniecDev.Application.Abstractions;

/// <summary>Holds a game file open and gives the PC's users write rights to it or to its folder (#1707).</summary>
public interface IGameFolderGrantor
{
    Result<IHeldGameFile> Hold(string datFilePath);
}

/// <summary>
/// An open game file. While it is held, Windows lets nobody rename or replace it or a folder above it, so
/// the grant lands on the folder these facts describe.
/// </summary>
public interface IHeldGameFile : IDisposable
{
    GameFolderFacts Facts { get; }

    /// <summary>
    /// Lists every folder inside the game folder with its owner. Called only for a path the cheap rules passed:
    /// a large tree takes long to walk. A folder that cannot be listed is a failure.
    /// </summary>
    Result<GameFolderTree> ReadTree();

    /// <summary>
    /// Starts Windows' own tool with admin rights, which shows the prompt, and waits for it to end. A "No"
    /// at the prompt is <c>GameFolderAccess.PromptDeclined</c>.
    /// </summary>
    /// <returns>The tool's exit code. Only a new write check says whether the rights are there.</returns>
    Task<Result<int>> GrantAsync(GameFolderGrantScope scope, CancellationToken cancellationToken);
}

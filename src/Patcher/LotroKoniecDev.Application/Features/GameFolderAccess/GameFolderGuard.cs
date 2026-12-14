using LotroKoniecDev.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>
/// Says whether the app may ask for write rights to the folder of a held game file. The question and the
/// grant both go through it, because the player can take minutes to answer.
/// </summary>
internal sealed partial class GameFolderGuard
{
    private readonly IWriteAccessChecker _writeAccessChecker;
    private readonly ILogger<GameFolderGuard> _logger;

    /// <remarks>
    /// The tries come last: each makes a short-lived file and folder, and a folder refused by its path or its
    /// owners must get none. Every folder inside counts, because a grant of the whole folder reaches them all.
    /// </remarks>
    public GameFolderRefusal? FindRefusal(IHeldGameFile gameFile)
    {
        ArgumentNullException.ThrowIfNull(gameFile);

        if (GameFolderGrantPolicy.FindRefusal(gameFile.Facts) is { } pathRefusal)
        {
            return pathRefusal;
        }

        Result<GameFolderTree> tree = gameFile.ReadTree();
        if (tree.IsFailure)
        {
            LogTreeUnreadable(_logger, tree.Error.Message);
            return GameFolderRefusal.FolderUnreadable;
        }

        if (GameFolderGrantPolicy.FindRefusal(tree.Value) is { } treeRefusal)
        {
            return treeRefusal;
        }

        return tree.Value.Subfolders.Prepend(gameFile.Facts.Folder).Any(_writeAccessChecker.CanAddTo)
            ? GameFolderRefusal.PlayerCanCreateFiles
            : null;
    }

    public GameFolderGuard(IWriteAccessChecker writeAccessChecker, ILogger<GameFolderGuard> logger)
    {
        _writeAccessChecker = writeAccessChecker;
        _logger = logger;
    }

    [LoggerMessage(
        EventId = EventIds.GameFolderTreeUnreadable,
        Level = LogLevel.Warning,
        Message = "A folder inside the game folder could not be read, so the app does not ask for rights: {Error}")]
    private static partial void LogTreeUnreadable(ILogger logger, string error);
}

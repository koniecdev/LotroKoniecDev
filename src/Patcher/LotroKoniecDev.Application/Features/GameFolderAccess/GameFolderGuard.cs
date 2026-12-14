using LotroKoniecDev.Application.Abstractions;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>
/// Says whether the app may ask for write rights to the folder of a held game file. The question and the
/// grant both go through it, because the player can take minutes to answer.
/// </summary>
internal sealed class GameFolderGuard
{
    private readonly IWriteAccessChecker _writeAccessChecker;

    /// <remarks>
    /// The tries come last: each makes a short-lived file and folder, and a folder refused by its path must get
    /// none. Every folder inside counts, because a grant of the whole folder reaches them all.
    /// </remarks>
    public GameFolderRefusal? FindRefusal(GameFolderFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (GameFolderGrantPolicy.FindRefusal(facts) is { } refusal)
        {
            return refusal;
        }

        return facts.Subfolders.Prepend(facts.Folder).Any(_writeAccessChecker.CanAddTo)
            ? GameFolderRefusal.PlayerCanCreateFiles
            : null;
    }

    public GameFolderGuard(IWriteAccessChecker writeAccessChecker)
    {
        _writeAccessChecker = writeAccessChecker;
    }
}

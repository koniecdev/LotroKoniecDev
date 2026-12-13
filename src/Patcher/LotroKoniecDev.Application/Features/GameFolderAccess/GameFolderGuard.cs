using LotroKoniecDev.Application.Abstractions;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>
/// Says whether the app may ask for write rights to the folder of a held game file. The question and the
/// grant both go through it, because the player can take minutes to answer.
/// </summary>
internal sealed class GameFolderGuard
{
    private readonly IWriteAccessChecker _writeAccessChecker;

    /// <remarks>The write try comes last: it makes a short-lived file, and a folder refused by its path must get none.</remarks>
    public GameFolderRefusal? FindRefusal(GameFolderFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (GameFolderGrantPolicy.FindRefusal(facts) is { } refusal)
        {
            return refusal;
        }

        return _writeAccessChecker.CanWriteTo(facts.Folder) ? GameFolderRefusal.PlayerCanCreateFiles : null;
    }

    public GameFolderGuard(IWriteAccessChecker writeAccessChecker)
    {
        _writeAccessChecker = writeAccessChecker;
    }
}

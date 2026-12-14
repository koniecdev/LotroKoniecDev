namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <param name="Folder">The real game folder, with every link resolved, or <c>null</c> when nothing has to be asked.</param>
public sealed record GameFolderAccessResponse(GameFolderAccessState State, string? Folder)
{
    public static GameFolderAccessResponse NotNeeded { get; } = new(GameFolderAccessState.NotNeeded, null);

    public static GameFolderAccessResponse ConsentNeeded(string folder) => new(GameFolderAccessState.ConsentNeeded, folder);

    public static GameFolderAccessResponse Refused(string folder) => new(GameFolderAccessState.Refused, folder);
}

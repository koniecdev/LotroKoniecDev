using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <param name="ShownFolder">The folder the player read in the question; rights to any other folder are never given.</param>
public sealed record GrantGameFolderAccessCommand(
    string DatFilePath,
    string ShownFolder,
    GameFolderGrantScope Scope) : ICommand<Result<GameFolderGrantOutcome>>;

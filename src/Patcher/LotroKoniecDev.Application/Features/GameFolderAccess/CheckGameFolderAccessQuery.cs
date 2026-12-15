using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

public sealed record CheckGameFolderAccessQuery(string DatFilePath, GameFolderAccessNeed Need = GameFolderAccessNeed.GameFile)
    : IQuery<Result<GameFolderAccessResponse>>;

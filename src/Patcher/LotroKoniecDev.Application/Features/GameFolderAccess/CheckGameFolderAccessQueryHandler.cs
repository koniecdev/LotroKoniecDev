using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>
/// Whether „Graj” must ask the player for write rights first (#1707). The rights on the game file are the
/// only state: no choice is saved, so a file the launcher made again is asked about again.
/// </summary>
internal sealed partial class CheckGameFolderAccessQueryHandler
    : IQueryHandler<CheckGameFolderAccessQuery, Result<GameFolderAccessResponse>>
{
    private readonly IWriteAccessChecker _writeAccessChecker;
    private readonly IGameFolderGrantor _grantor;
    private readonly GameFolderGuard _guard;
    private readonly ILogger<CheckGameFolderAccessQueryHandler> _logger;

    public ValueTask<Result<GameFolderAccessResponse>> Handle(
        CheckGameFolderAccessQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return string.IsNullOrWhiteSpace(query.DatFilePath)
            ? new ValueTask<Result<GameFolderAccessResponse>>(Result.Failure<GameFolderAccessResponse>(
                Error.Validation($"{nameof(CheckGameFolderAccessQuery)}.Validation", "DatFilePath must not be empty.")))
            : new ValueTask<Result<GameFolderAccessResponse>>(Result.Success(Check(query.DatFilePath)));
    }

    public CheckGameFolderAccessQueryHandler(
        IWriteAccessChecker writeAccessChecker,
        IGameFolderGrantor grantor,
        GameFolderGuard guard,
        ILogger<CheckGameFolderAccessQueryHandler> logger)
    {
        _writeAccessChecker = writeAccessChecker;
        _grantor = grantor;
        _guard = guard;
        _logger = logger;
    }

    private GameFolderAccessResponse Check(string datFilePath)
    {
        if (_writeAccessChecker.CheckFile(datFilePath).Refusal is not DatFileWriteRefusal.AccessDenied)
        {
            return GameFolderAccessResponse.NotNeeded;
        }

        // A file that cannot even be read gets no question: the patch itself says what is wrong.
        Result<IHeldGameFile> held = _grantor.Hold(datFilePath);
        if (held.IsFailure)
        {
            LogNotHeld(_logger, held.Error.Message);
            return GameFolderAccessResponse.NotNeeded;
        }

        using IHeldGameFile gameFile = held.Value;
        string folder = gameFile.Facts.Folder;
        if (_guard.FindRefusal(gameFile.Facts) is { } refusal)
        {
            LogFolderRefused(_logger, folder, refusal);
            return GameFolderAccessResponse.Refused(folder);
        }

        return GameFolderAccessResponse.ConsentNeeded(folder);
    }

    [LoggerMessage(
        EventId = EventIds.GameFolderGameFileNotHeld,
        Level = LogLevel.Warning,
        Message = "Windows refuses a write to the game file, and it cannot be read either, so the app does not ask for rights: {Error}")]
    private static partial void LogNotHeld(ILogger logger, string error);

    [LoggerMessage(
        EventId = EventIds.GameFolderRefused,
        Level = LogLevel.Warning,
        Message = "Windows refuses a write to the game file in {Folder}, and the app must not ask for rights to that folder: {Refusal}")]
    private static partial void LogFolderRefused(ILogger logger, string folder, GameFolderRefusal refusal);
}

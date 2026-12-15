using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

/// <summary>
/// Gives the PC's users write rights to the game folder, or to the game file alone, after the player's
/// choice (#1707). The game file stays open from the guard to the end of the grant, so no folder above it
/// can be renamed or replaced in between.
/// </summary>
internal sealed partial class GrantGameFolderAccessCommandHandler
    : ICommandHandler<GrantGameFolderAccessCommand, Result<GameFolderGrantOutcome>>
{
    private readonly IWriteAccessChecker _writeAccessChecker;
    private readonly IGameFolderGrantor _grantor;
    private readonly GameFolderGuard _guard;
    private readonly IValidator<GrantGameFolderAccessCommand> _validator;
    private readonly ILogger<GrantGameFolderAccessCommandHandler> _logger;

    public async ValueTask<Result<GameFolderGrantOutcome>> Handle(
        GrantGameFolderAccessCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return Result.Failure<GameFolderGrantOutcome>(
                validationResult.ToValidationError(nameof(GrantGameFolderAccessCommand)));
        }

        Result<IHeldGameFile> held = _grantor.Hold(command.DatFilePath);
        if (held.IsFailure)
        {
            return Result.Failure<GameFolderGrantOutcome>(held.Error);
        }

        using IHeldGameFile gameFile = held.Value;
        string folder = gameFile.Facts.Folder;
        if (!string.Equals(folder, command.ShownFolder, StringComparison.Ordinal))
        {
            return Result.Failure<GameFolderGrantOutcome>(
                DomainErrors.GameFolderAccess.FolderChanged(command.ShownFolder, folder));
        }

        if (_guard.FindRefusal(gameFile) is { } refusal)
        {
            return Result.Failure<GameFolderGrantOutcome>(
                DomainErrors.GameFolderAccess.FolderRefused(folder, refusal.ToString()));
        }

        Result<int> granted = await gameFile.GrantAsync(command.Scope, cancellationToken);
        if (granted.IsFailure)
        {
            if (granted.Error.Code != DomainErrors.GameFolderAccess.PromptDeclinedCode)
            {
                return Result.Failure<GameFolderGrantOutcome>(granted.Error);
            }

            LogPromptDeclined(_logger, folder);
            return Result.Success(GameFolderGrantOutcome.PromptDeclined);
        }

        LogGrantEnded(_logger, command.Scope, folder, granted.Value);

        // The file decides, not the tool's exit code. Any other refusal, such as a running game, is not
        // about the rights, and the patch reports it itself. After an earlier grant of the file alone, the file
        // passes even when this grant of the folder failed, so the folder is checked too (spec 0022).
        bool isStillDenied = _writeAccessChecker.CheckFile(command.DatFilePath).Refusal is DatFileWriteRefusal.AccessDenied
            || command.Scope is GameFolderGrantScope.WholeFolder && !_writeAccessChecker.CanWriteTo(folder);
        return isStillDenied
            ? Result.Failure<GameFolderGrantOutcome>(DomainErrors.GameFolderAccess.StillDenied(folder, granted.Value))
            : Result.Success(GameFolderGrantOutcome.Granted);
    }

    public GrantGameFolderAccessCommandHandler(
        IWriteAccessChecker writeAccessChecker,
        IGameFolderGrantor grantor,
        GameFolderGuard guard,
        IValidator<GrantGameFolderAccessCommand> validator,
        ILogger<GrantGameFolderAccessCommandHandler> logger)
    {
        _writeAccessChecker = writeAccessChecker;
        _grantor = grantor;
        _guard = guard;
        _validator = validator;
        _logger = logger;
    }

    [LoggerMessage(
        EventId = EventIds.GameFolderGrantDeclined,
        Level = LogLevel.Information,
        Message = "The player said no at the Windows prompt, so the rights to {Folder} did not change")]
    private static partial void LogPromptDeclined(ILogger logger, string folder);

    [LoggerMessage(
        EventId = EventIds.GameFolderGrantEnded,
        Level = LogLevel.Information,
        Message = "Gave write rights ({Scope}) in {Folder}; icacls ended with {ExitCode}")]
    private static partial void LogGrantEnded(ILogger logger, GameFolderGrantScope scope, string folder, int exitCode);
}

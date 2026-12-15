using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Core.Errors;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <summary>
/// The uninstaller's „Tak” (spec 0022, owner decision of 2026-12-14): the game file and any file set aside go, so
/// the launcher makes a clean English file at its next start. The game's patch state goes too and the game is
/// marked clean, so a later install of the app patches from zero.
/// </summary>
internal sealed partial class RestoreEnglishCommandHandler : ICommandHandler<RestoreEnglishCommand, Result>
{
    private readonly ICleanStartFiles _files;
    private readonly IGameProcessDetector _processDetector;
    private readonly IValidator<RestoreEnglishCommand> _validator;
    private readonly ILogger<RestoreEnglishCommandHandler> _logger;

    public ValueTask<Result> Handle(RestoreEnglishCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return new ValueTask<Result>(Result.Failure(validationResult.ToValidationError(nameof(RestoreEnglishCommand))));
        }

        return new ValueTask<Result>(Restore(command));
    }

    public RestoreEnglishCommandHandler(
        ICleanStartFiles files,
        IGameProcessDetector processDetector,
        IValidator<RestoreEnglishCommand> validator,
        ILogger<RestoreEnglishCommandHandler> logger)
    {
        _files = files;
        _processDetector = processDetector;
        _validator = validator;
        _logger = logger;
    }

    private Result Restore(RestoreEnglishCommand command)
    {
        // A running game can hold the file with delete sharing, so a delete that works is no proof it is closed.
        if (_processDetector.IsLotroRunning())
        {
            return Result.Failure(DomainErrors.GameLaunch.GameAlreadyRunning);
        }

        // The stored hash goes first: once the game file is gone no „Graj” comes to fix the state, and a hash left
        // behind would make a later install skip the patch on the launcher's clean file.
        Result hashForgotten = _files.ForgetStoredHash(command.Files);
        if (hashForgotten.IsFailure)
        {
            return hashForgotten;
        }

        Result gameFileDeleted = _files.DeleteGameFile(command.DatFilePath);
        if (gameFileDeleted.IsFailure)
        {
            return gameFileDeleted;
        }

        Result oldFileDeleted = _files.DeleteSetAside(command.DatFilePath);
        if (oldFileDeleted.IsFailure)
        {
            return oldFileDeleted;
        }

        Result reset = _files.ResetPatchState(command.Files);
        if (reset.IsFailure)
        {
            return reset;
        }

        LogRestored(_logger);
        return Result.Success();
    }

    [LoggerMessage(
        EventId = EventIds.EnglishRestored,
        Level = LogLevel.Information,
        Message = "The uninstall deleted the game's text file, so the launcher makes a clean English one")]
    private static partial void LogRestored(ILogger logger);
}

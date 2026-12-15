using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Domain.Core.Errors;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <summary>
/// The uninstaller's answer (spec 0022, owner decision of 2026-12-14). „Tak” deletes the game file and the one
/// set aside, so the launcher makes a clean English file at its next start. „Nie” leaves one game file: the old
/// one when it is the only one, else the launcher's new one, as the „Graj” after a clean start would.
/// </summary>
internal sealed partial class RestoreEnglishCommandHandler
    : ICommandHandler<RestoreEnglishCommand, Result<EnglishRestoreOutcome>>
{
    private readonly ICleanStartFiles _files;
    private readonly IGameProcessDetector _processDetector;
    private readonly IValidator<RestoreEnglishCommand> _validator;
    private readonly ILogger<RestoreEnglishCommandHandler> _logger;

    public ValueTask<Result<EnglishRestoreOutcome>> Handle(RestoreEnglishCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return new ValueTask<Result<EnglishRestoreOutcome>>(
                Result.Failure<EnglishRestoreOutcome>(validationResult.ToValidationError(nameof(RestoreEnglishCommand))));
        }

        return new ValueTask<Result<EnglishRestoreOutcome>>(Restore(command));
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

    private Result<EnglishRestoreOutcome> Restore(RestoreEnglishCommand command)
    {
        CleanStartFileState state = _files.Inspect(command.DatFilePath);
        if (!command.RestoreEnglish && !state.HasSetAside)
        {
            return Result.Success(EnglishRestoreOutcome.NothingChanged);
        }

        // A running game can hold the file with delete sharing, so a delete that works is no proof it is closed.
        if (_processDetector.IsLotroRunning())
        {
            return Result.Failure<EnglishRestoreOutcome>(DomainErrors.GameLaunch.GameAlreadyRunning);
        }

        if (!command.RestoreEnglish && !state.HasGameFile)
        {
            Result putBack = _files.PutBack(command.DatFilePath);
            return putBack.IsFailure
                ? Result.Failure<EnglishRestoreOutcome>(putBack.Error)
                : Result.Success(EnglishRestoreOutcome.PutBack);
        }

        if (command.RestoreEnglish)
        {
            Result gameFileDeleted = _files.DeleteGameFile(command.DatFilePath);
            if (gameFileDeleted.IsFailure)
            {
                return Result.Failure<EnglishRestoreOutcome>(gameFileDeleted.Error);
            }
        }

        Result oldFileDeleted = _files.DeleteSetAside(command.DatFilePath);
        if (oldFileDeleted.IsFailure)
        {
            return Result.Failure<EnglishRestoreOutcome>(oldFileDeleted.Error);
        }

        Result reset = _files.ResetPatchState(command.Files);
        if (reset.IsFailure)
        {
            return Result.Failure<EnglishRestoreOutcome>(reset.Error);
        }

        EnglishRestoreOutcome outcome = command.RestoreEnglish ? EnglishRestoreOutcome.Restored : EnglishRestoreOutcome.OldFileDeleted;
        LogRestored(_logger, outcome);
        return Result.Success(outcome);
    }

    [LoggerMessage(
        EventId = EventIds.EnglishRestored,
        Level = LogLevel.Information,
        Message = "The uninstaller's question about the game's English ended with {Outcome}")]
    private static partial void LogRestored(ILogger logger, EnglishRestoreOutcome outcome);
}

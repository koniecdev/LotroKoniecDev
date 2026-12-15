using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.GameLaunching;

internal sealed partial class StartLauncherCommandHandler : ICommandHandler<StartLauncherCommand, Result>
{
    private readonly IGameLauncher _gameLauncher;
    private readonly IValidator<StartLauncherCommand> _validator;
    private readonly ILogger<StartLauncherCommandHandler> _logger;

    public ValueTask<Result> Handle(StartLauncherCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return new ValueTask<Result>(Result.Failure(validationResult.ToValidationError(nameof(StartLauncherCommand))));
        }

        // The folder, never the game file: a clean start has just renamed it.
        Result launched = _gameLauncher.Launch(command.GameFolder);
        if (launched.IsSuccess)
        {
            LogLauncherOnly(_logger, command.GameFolder);
        }

        return new ValueTask<Result>(launched);
    }

    public StartLauncherCommandHandler(
        IGameLauncher gameLauncher,
        IValidator<StartLauncherCommand> validator,
        ILogger<StartLauncherCommandHandler> logger)
    {
        _gameLauncher = gameLauncher;
        _validator = validator;
        _logger = logger;
    }

    [LoggerMessage(
        EventId = EventIds.CleanStartLauncherOnly,
        Level = LogLevel.Information,
        Message = "Started only the launcher in {GameFolder}, with no download and no patch")]
    private static partial void LogLauncherOnly(ILogger logger, string gameFolder);
}

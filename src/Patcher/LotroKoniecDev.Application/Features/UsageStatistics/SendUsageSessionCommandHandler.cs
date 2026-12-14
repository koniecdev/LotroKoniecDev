using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.UsageStatistics;

internal sealed partial class SendUsageSessionCommandHandler : ICommandHandler<SendUsageSessionCommand, Result>
{
    private readonly IUsageSessionSender _sender;
    private readonly IValidator<SendUsageSessionCommand> _validator;
    private readonly ILogger<SendUsageSessionCommandHandler> _logger;

    public async ValueTask<Result> Handle(SendUsageSessionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return Result.Failure(validationResult.ToValidationError(nameof(SendUsageSessionCommand)));
        }

        Result sent = await _sender.SendAsync(command.Update, cancellationToken);
        if (sent.IsFailure)
        {
            LogNotSent(_logger, command.Update.Status, sent.Error.Code, sent.Error.Message);
            return sent;
        }

        LogSent(_logger, command.Update.Status);
        return sent;
    }

    public SendUsageSessionCommandHandler(
        IUsageSessionSender sender,
        IValidator<SendUsageSessionCommand> validator,
        ILogger<SendUsageSessionCommandHandler> logger)
    {
        _sender = sender;
        _validator = validator;
        _logger = logger;
    }

    /// <summary>Debug: one comes at every start.</summary>
    [LoggerMessage(
        EventId = EventIds.UsageSessionSent,
        Level = LogLevel.Debug,
        Message = "A usage session update ({Status}) was sent")]
    private static partial void LogSent(ILogger logger, UsageSessionStatus status);

    /// <summary>Debug: no network and a full limit are normal, and the update waits for the next start.</summary>
    [LoggerMessage(
        EventId = EventIds.UsageSessionNotSent,
        Level = LogLevel.Debug,
        Message = "A usage session update ({Status}) was not sent ({Code}): {Error}")]
    private static partial void LogNotSent(ILogger logger, UsageSessionStatus status, string code, string error);
}

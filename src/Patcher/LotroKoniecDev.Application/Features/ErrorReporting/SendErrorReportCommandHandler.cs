using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

internal sealed partial class SendErrorReportCommandHandler : ICommandHandler<SendErrorReportCommand, Result>
{
    private readonly IErrorReportSender _sender;
    private readonly IValidator<SendErrorReportCommand> _validator;
    private readonly ILogger<SendErrorReportCommandHandler> _logger;

    public async ValueTask<Result> Handle(SendErrorReportCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidationResult validationResult = _validator.Validate(command);
        if (!validationResult.IsValid)
        {
            return Result.Failure(validationResult.ToValidationError(nameof(SendErrorReportCommand)));
        }

        Result sent = await _sender.SendAsync(command.Payload, cancellationToken);
        if (sent.IsFailure)
        {
            LogNotSent(_logger, command.Payload.ReportNumber, sent.Error.Code, sent.Error.Message);
            return sent;
        }

        LogSent(_logger, command.Payload.ReportNumber);
        return sent;
    }

    public SendErrorReportCommandHandler(
        IErrorReportSender sender,
        IValidator<SendErrorReportCommand> validator,
        ILogger<SendErrorReportCommandHandler> logger)
    {
        _sender = sender;
        _validator = validator;
        _logger = logger;
    }

    [LoggerMessage(
        EventId = EventIds.ErrorReportSent,
        Level = LogLevel.Information,
        Message = "The player sent the error report {ReportNumber}")]
    private static partial void LogSent(ILogger logger, string reportNumber);

    /// <summary>Information: no network and a full monthly limit are normal (#977).</summary>
    [LoggerMessage(
        EventId = EventIds.ErrorReportNotSent,
        Level = LogLevel.Information,
        Message = "The error report {ReportNumber} was not sent ({Code}): {Error}")]
    private static partial void LogNotSent(ILogger logger, string reportNumber, string code, string error);
}

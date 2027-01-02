using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Features.Auth;

internal sealed partial class ForgotPassword : IApiEndpoint
{
    internal sealed record Command(string Email) : ICommand<Result>;

    internal sealed class CommandValidator : AbstractValidator<Command>
    {
        public CommandValidator()
        {
            RuleFor(x => x.Email)
                .NotEmpty().WithMessage("A valid email address is required.")
                .MaximumLength(EmailConstants.MaxLength)
                    .WithMessage($"Email must not exceed {EmailConstants.MaxLength} characters.")
                .Matches(EmailConstants.RegexPattern)
                    .WithMessage("A valid email address is required.");
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result>
    {
        private readonly IPasswordResetRequestService _passwordResetRequestService;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public Handler(
            IPasswordResetRequestService passwordResetRequestService,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _passwordResetRequestService = passwordResetRequestService;
            _validator = validator;
            _logger = logger;
        }

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                return Result.Failure(validationResult.ToValidationError(nameof(ForgotPassword)));
            }

            return await _passwordResetRequestService.RequestAsync(
                command.Email,
                outcome => Answer(outcome, command.Email),
                cancellationToken);
        }

        /// <summary>
        /// Success on every branch, so nobody can learn which e-mails are registered.
        /// </summary>
        private Result Answer(PasswordResetRequestOutcome outcome, string email)
        {
            switch (outcome.Status)
            {
                case PasswordResetRequestStatus.UnknownAddress:
                    string maskedEmail = email.MaskEmail();
                    LogPasswordResetNonExistent(_logger, maskedEmail);
                    break;

                case PasswordResetRequestStatus.Throttled:
                    LogPasswordResetThrottled(_logger, email.MaskEmail());
                    break;
            }

            return Result.Success();
        }

        [LoggerMessage(EventId = EventIds.ForgotPasswordNonExistent, Level = LogLevel.Information, Message = "Password reset requested for non-existent email {Email}")]
        private static partial void LogPasswordResetNonExistent(ILogger logger, string email);

        [LoggerMessage(EventId = EventIds.PasswordResetRequestThrottled, Level = LogLevel.Warning, Message = "Password reset request throttled for {Email}: the send budget is spent")]
        private static partial void LogPasswordResetThrottled(ILogger logger, string email);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("auth/forgot-password", async (
                ForgotPasswordRequest request,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(request.Email);

                Result commandResult = await handler.Handle(command, cancellationToken);

                return commandResult.IsFailure
                    ? Results.Problem(commandResult.Error.ToProblemDetails())
                    : Results.Ok();
            })
            .AllowAnonymous()
            .RequireRateLimiting("forgot-password-limit")
            .WithName(nameof(ForgotPassword))
            .WithTags("Authentication")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}

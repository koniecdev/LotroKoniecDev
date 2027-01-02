using System.Diagnostics;
using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Features.Auth;

internal sealed partial class ResetPassword : IApiEndpoint
{
    internal sealed record Command(
        string Email,
        string Token,
        string NewPassword) : ICommand<Result>;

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

            RuleFor(x => x.Token)
                .NotEmpty().WithMessage("Reset token is required.");

            RuleFor(x => x.NewPassword).ApplyPasswordRules();
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result>
    {
        private readonly IPasswordResetService _passwordResetService;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public Handler(
            IPasswordResetService passwordResetService,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _passwordResetService = passwordResetService;
            _validator = validator;
            _logger = logger;
        }

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                return Result.Failure(validationResult.ToValidationError(nameof(ResetPassword)));
            }

            return await _passwordResetService.ResetAsync(
                command.Email, command.Token, command.NewPassword, Answer);
        }

        private Result Answer(PasswordResetOutcome outcome)
        {
            switch (outcome)
            {
                case { Status: PasswordResetStatus.Completed }:
                    return Result.Success();

                case { Status: PasswordResetStatus.InvalidLink }:
                    return Result.Failure(AuthErrors.InvalidPasswordResetToken);

                // The general error hides the account's state.
                case { Status: PasswordResetStatus.DeletionScheduled, UserId: { } userId }:
                    LogPasswordResetBlockedDeletionScheduled(_logger, userId);
                    return Result.Failure(AuthErrors.InvalidPasswordResetToken);

                case { Status: PasswordResetStatus.BreachedPassword }:
                    return Result.Failure(AuthErrors.PasswordFoundInBreaches);

                case { Status: PasswordResetStatus.Refused, UserId: { } userId, Errors: { } identityErrors }:
                    string errors = string.Join(", ", identityErrors.Select(error => error.Description));
                    LogPasswordResetFailed(_logger, userId, errors);
                    return Result.Failure(AuthErrors.PasswordResetFailed(errors));

                default:
                    throw new UnreachableException($"A password reset has no answer for '{outcome.Status}'.");
            }
        }

        [LoggerMessage(EventId = EventIds.ResetPasswordFailed, Level = LogLevel.Warning, Message = "Password reset failed for user {UserId}. Errors: {Errors}")]
        private static partial void LogPasswordResetFailed(ILogger logger, Guid userId, string errors);

        [LoggerMessage(EventId = EventIds.ResetPasswordDeletionScheduled, Level = LogLevel.Warning, Message = "Password reset blocked for user {UserId}: account deletion is scheduled")]
        private static partial void LogPasswordResetBlockedDeletionScheduled(ILogger logger, Guid userId);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("auth/reset-password", async (
                ResetPasswordRequest request,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(request.Email, request.Token, request.NewPassword);

                Result commandResult = await handler.Handle(command, cancellationToken);

                return commandResult.IsFailure
                    ? Results.Problem(commandResult.Error.ToProblemDetails())
                    : Results.Ok();
            })
            .AllowAnonymous()
            .RequireRateLimiting("auth-endpoint-limit")
            .WithName("ResetPassword")
            .WithTags("Authentication")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}

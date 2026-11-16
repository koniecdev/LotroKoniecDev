using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.SecurityEvents;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Services.Sessions;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;

using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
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
        /// <summary>
        /// Lets every path verify exactly one hash.
        /// </summary>
        private static readonly string DummyPasswordHash =
            new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), "DummyP@ssw0rd!");

        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IUserSessionRevoker _sessionRevoker;
        private readonly IResponseTimeFloor _responseTimeFloor;
        private readonly SecurityEventWriter _securityEvents;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public Handler(
            UserManager<ApplicationUser> userManager,
            IUserSessionRevoker sessionRevoker,
            IResponseTimeFloor responseTimeFloor,
            SecurityEventWriter securityEvents,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _userManager = userManager;
            _sessionRevoker = sessionRevoker;
            _responseTimeFloor = responseTimeFloor;
            _securityEvents = securityEvents;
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

            // The branches differ in cost: a wrong token fails at a cheap check, and a scheduled deletion
            // returns before it (ADR-0059).
            return await _responseTimeFloor.HoldAsync(
                ResponseTimeFloors.AccountLookup,
                () => ResetAsync(command));
        }

        private async Task<Result> ResetAsync(Command command)
        {
            ApplicationUser? user = await _userManager.FindByEmailAsync(command.Email);

            // The dummy hash runs on every path: the second layer under the floor (ADR-0059 §5).
            _ = _userManager.PasswordHasher.VerifyHashedPassword(
                new ApplicationUser(), DummyPasswordHash, "DummyP@ssw0rd!");

            if (user is null)
            {
                return Result.Failure(AuthErrors.InvalidPasswordResetToken);
            }

            // During a scheduled deletion only the cancel link brings the account back. The general error
            // hides the account's state.
            if (user.DeletionScheduledAt is not null)
            {
                LogPasswordResetBlockedDeletionScheduled(_logger, user.Id);
                return Result.Failure(AuthErrors.InvalidPasswordResetToken);
            }

            IdentityResult identityResult = await _securityEvents.RecordWithAsync(
                () => _userManager.ResetPasswordAsync(user, command.Token, command.NewPassword),
                _securityEvents.Describe(
                    user.Id, SecurityEventKind.PasswordResetCompleted, SecurityEventActor.MailLinkHolder, user.Email));

            if (!identityResult.Succeeded)
            {
                if (identityResult.Errors.Any(e => e.Code is "InvalidToken"))
                {
                    return Result.Failure(AuthErrors.InvalidPasswordResetToken);
                }

                if (identityResult.IsBreachedPassword)
                {
                    return Result.Failure(AuthErrors.PasswordFoundInBreaches);
                }

                string errors = string.Join(", ", identityResult.Errors.Select(e => e.Description));
                LogPasswordResetFailed(_logger, user.Id, errors);
                return Result.Failure(AuthErrors.PasswordResetFailed(errors));
            }

            // ResetPasswordAsync gave the account a new security stamp in its one save (#874).
            await _sessionRevoker.RevokeAllAsync(user.Id.ToString());

            return Result.Success();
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

using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.SecurityEvents;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.EmailConfirmation;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;

using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Features.Auth;

internal sealed partial class ConfirmEmail : IApiEndpoint
{
    internal sealed record Command(string Email, string Token) : ICommand<Result>;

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
                .NotEmpty().WithMessage("Confirmation token is required.");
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
        private readonly IResponseTimeFloor _responseTimeFloor;
        private readonly SecurityEventWriter _securityEvents;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public Handler(
            UserManager<ApplicationUser> userManager,
            IResponseTimeFloor responseTimeFloor,
            SecurityEventWriter securityEvents,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _userManager = userManager;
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
                return Result.Failure(validationResult.ToValidationError(nameof(ConfirmEmail)));
            }

            // The branches differ in cost: a wrong token fails at a cheap check, and a confirmed address
            // returns before it (ADR-0059).
            return await _responseTimeFloor.HoldAsync(
                ResponseTimeFloors.AccountLookup,
                () => ConfirmAsync(command));
        }

        private async Task<Result> ConfirmAsync(Command command)
        {
            ApplicationUser? user = await _userManager.FindByEmailAsync(command.Email);

            // The dummy hash runs on every path: the second layer under the floor (ADR-0059 §5).
            _ = _userManager.PasswordHasher.VerifyHashedPassword(
                new ApplicationUser(), DummyPasswordHash, "DummyP@ssw0rd!");

            if (user is null)
            {
                return Result.Failure(AuthErrors.InvalidEmailConfirmationToken);
            }

            if (user.EmailConfirmed)
            {
                return Result.Failure(AuthErrors.InvalidEmailConfirmationToken);
            }

            IdentityResult identityResult = await _securityEvents.RecordWithAsync(
                () => _userManager.ConfirmEmailAsync(user, command.Token),
                _securityEvents.Describe(
                    user.Id, SecurityEventKind.EmailConfirmed, SecurityEventActor.MailLinkHolder, user.Email));

            if (identityResult.Succeeded)
            {
                return Result.Success();
            }

            if (identityResult.Errors.Any(e => e.Code is "InvalidToken"))
            {
                return Result.Failure(AuthErrors.InvalidEmailConfirmationToken);
            }

            string errors = string.Join(", ", identityResult.Errors.Select(e => e.Description));
            LogEmailConfirmationFailed(_logger, user.Id, errors);
            return Result.Failure(AuthErrors.EmailConfirmationFailed(errors));
        }

        [LoggerMessage(EventId = EventIds.EmailConfirmationFailed, Level = LogLevel.Warning, Message = "Email confirmation failed for user {UserId}. Errors: {Errors}")]
        private static partial void LogEmailConfirmationFailed(ILogger logger, Guid userId, string errors);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("auth/confirm-email", async (
                ConfirmEmailRequest request,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(request.Email, request.Token);

                Result commandResult = await handler.Handle(command, cancellationToken);

                return commandResult.IsFailure
                    ? Results.Problem(commandResult.Error.ToProblemDetails())
                    : Results.Ok();
            })
            .AllowAnonymous()
            .RequireRateLimiting("auth-endpoint-limit")
            .WithName(nameof(ConfirmEmail))
            .WithTags("Authentication")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}

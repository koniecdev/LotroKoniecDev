using System.Diagnostics;
using FluentValidation;
using FluentValidation.Results;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.EmailConfirmation;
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
        private readonly IEmailConfirmationService _emailConfirmationService;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public Handler(
            IEmailConfirmationService emailConfirmationService,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _emailConfirmationService = emailConfirmationService;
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

            return await _emailConfirmationService.ConfirmAsync(command.Email, command.Token, Answer);
        }

        private Result Answer(EmailConfirmationOutcome outcome)
        {
            switch (outcome)
            {
                case { Status: EmailConfirmationStatus.Confirmed }:
                    return Result.Success();

                // Unlike the page, which shows success for a good token on a confirmed account (ADR-0059 §7).
                case { Status: EmailConfirmationStatus.InvalidLink or EmailConfirmationStatus.AlreadyConfirmed }:
                    return Result.Failure(AuthErrors.InvalidEmailConfirmationToken);

                case { Status: EmailConfirmationStatus.Refused, UserId: { } userId, Errors: { } identityErrors }:
                    string errors = string.Join(", ", identityErrors.Select(error => error.Description));
                    LogEmailConfirmationFailed(_logger, userId, errors);
                    return Result.Failure(AuthErrors.EmailConfirmationFailed(errors));

                default:
                    throw new UnreachableException($"An e-mail confirmation has no answer for '{outcome.Status}'.");
            }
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

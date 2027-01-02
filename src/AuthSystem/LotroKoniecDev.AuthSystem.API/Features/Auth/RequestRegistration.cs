using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Features.Auth;

/// <summary>
/// The sign-up form. It queues the same message for every address and never looks the address up, so
/// nothing in the answer can depend on it (ADR-0093). The account comes from <see cref="CompleteRegistration"/>.
/// </summary>
internal sealed partial class RequestRegistration : IApiEndpoint
{
    internal sealed record Command(
        string Email,
        bool AcceptedPrivacyPolicy,
        bool AcceptedTermsOfService) : ICommand<Result>;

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

            RuleFor(x => x.AcceptedPrivacyPolicy)
                .Equal(true).WithMessage("You must accept the privacy policy to register.");

            RuleFor(x => x.AcceptedTermsOfService)
                .Equal(true).WithMessage("You must accept the terms of service to register.");
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result>
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly AuthDbContext _db;
        private readonly OutboxWriter _outboxWriter;
        private readonly IRegistrationMailboxThrottle _mailboxThrottle;
        private readonly IResponseTimeFloor _responseTimeFloor;
        private readonly TimeProvider _timeProvider;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                return Result.Failure(validationResult.ToValidationError(nameof(RequestRegistration)));
            }

            // The validator let only accepted documents through, so this is the time of both consents.
            RegistrationRequested message = new(command.Email, _timeProvider.GetUtcNow());

            return await _responseTimeFloor.HoldAsync(
                ResponseTimeFloors.Registration,
                () => QueueMailAsync(message, cancellationToken));
        }

        public Handler(
            UserManager<ApplicationUser> userManager,
            AuthDbContext db,
            OutboxWriter outboxWriter,
            IRegistrationMailboxThrottle mailboxThrottle,
            IResponseTimeFloor responseTimeFloor,
            TimeProvider timeProvider,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _userManager = userManager;
            _db = db;
            _outboxWriter = outboxWriter;
            _mailboxThrottle = mailboxThrottle;
            _responseTimeFloor = responseTimeFloor;
            _timeProvider = timeProvider;
            _validator = validator;
            _logger = logger;
        }

        /// <summary>
        /// The permit is the last step before the commit, so a database that is down uses up nobody's budget.
        /// A replay after a passing error writes a new row and takes no second permit. If only the commit's
        /// answer was lost, the person gets two good links instead of an error page.
        /// </summary>
        private async Task<Result> QueueMailAsync(RegistrationRequested message, CancellationToken cancellationToken)
        {
            bool permitTaken = false;

            // With EnableRetryOnFailure on, EF refuses our own transaction outside an execution strategy.
            IExecutionStrategy executionStrategy = _db.Database.CreateExecutionStrategy();

            return await executionStrategy.ExecuteAsync(async () =>
            {
                _db.ChangeTracker.Clear();

                await using IDbContextTransaction transaction =
                    await _db.Database.BeginTransactionAsync(cancellationToken);

                _outboxWriter.Enqueue(message);
                await _db.SaveChangesAsync(cancellationToken);

                permitTaken = permitTaken || TryTakePermit(message.Email);
                if (!permitTaken)
                {
                    LogMailboxThrottled(_logger, message.Email.MaskEmail());
                    return Result.Failure(AuthErrors.RegistrationMailboxThrottled);
                }

                await transaction.CommitAsync(cancellationToken);
                return Result.Success();
            });
        }

        private bool TryTakePermit(string email) =>
            _mailboxThrottle.TryAcquire(MailboxKey.FromNormalizedEmail(_userManager.NormalizeEmail(email)));

        [LoggerMessage(EventId = EventIds.RegisterMailboxThrottled, Level = LogLevel.Warning, Message = "Registration refused for {Email}: the registration budget of the inbox is spent")]
        private static partial void LogMailboxThrottled(ILogger logger, string email);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("auth/register", async (
                RegisterRequest request,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                Command command = new(
                    request.Email,
                    request.AcceptedPrivacyPolicy,
                    request.AcceptedTermsOfService);

                Result commandResult = await handler.Handle(command, cancellationToken);

                return commandResult.IsFailure
                    ? Results.Problem(commandResult.Error.ToProblemDetails())
                    : Results.Accepted();
            })
            .AllowAnonymous()
            // Keyed on the connection's address (ADR-0054 §3); Program.cs says why.
            .RequireRateLimiting("register-limit")
            .WithName(nameof(RequestRegistration))
            .WithTags("Authentication")
            .Produces(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}

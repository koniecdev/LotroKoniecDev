using System.Security.Claims;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.SecurityEvents;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Features.Auth;

/// <summary>
/// Starts an e-mail change. Nothing on the account changes until the link sent to the new mailbox is
/// used (ADR-0048).
/// </summary>
/// <remarks>
/// It never looks the new address up: <see cref="Services.Emails.EmailChangeRequestProcessor"/> decides
/// whether it is taken or reserved, so the answer here tells the caller nothing (#860). With no change to
/// the user row, the handler saves the outbox row itself, like <see cref="ForgotPassword"/>.
/// </remarks>
internal sealed partial class RequestEmailChange : IApiEndpoint
{
    internal sealed record Command(
        string UserId,
        string NewEmail,
        string CurrentPassword,
        string? IpAddress,
        string? UserAgent) : ICommand<Result>;

    internal sealed class CommandValidator : AbstractValidator<Command>
    {
        public CommandValidator()
        {
            RuleFor(x => x.UserId)
                .NotEmpty().WithMessage("User ID is required.");

            RuleFor(x => x.NewEmail)
                .NotEmpty().WithMessage("A valid email address is required.")
                .MaximumLength(EmailConstants.MaxLength)
                    .WithMessage($"Email must not exceed {EmailConstants.MaxLength} characters.")
                .Matches(EmailConstants.RegexPattern)
                    .WithMessage("A valid email address is required.");

            RuleFor(x => x.CurrentPassword)
                .NotEmpty().WithMessage("Current password is required.");
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result>
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly AuthDbContext _db;
        private readonly OutboxWriter _outboxWriter;
        private readonly IPasswordConfirmationThrottle _confirmationThrottle;
        private readonly IEmailChangeRecipientThrottle _recipientThrottle;
        private readonly SecurityEventWriter _securityEvents;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public Handler(
            UserManager<ApplicationUser> userManager,
            AuthDbContext db,
            OutboxWriter outboxWriter,
            IPasswordConfirmationThrottle confirmationThrottle,
            IEmailChangeRecipientThrottle recipientThrottle,
            SecurityEventWriter securityEvents,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _userManager = userManager;
            _db = db;
            _outboxWriter = outboxWriter;
            _confirmationThrottle = confirmationThrottle;
            _recipientThrottle = recipientThrottle;
            _securityEvents = securityEvents;
            _validator = validator;
            _logger = logger;
        }

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                return Result.Failure(validationResult.ToValidationError(nameof(RequestEmailChange)));
            }

            // The permit comes before the account is loaded (ADR-0053).
            if (!Guid.TryParse(command.UserId, out Guid userId))
            {
                return Result.Failure(AuthErrors.UserNotFound);
            }

            if (!_confirmationThrottle.TryAcquire(userId))
            {
                LogPasswordConfirmationThrottled(_logger, userId);
                return Result.Failure(AuthErrors.PasswordConfirmationThrottled);
            }

            ApplicationUser? user = await _userManager.FindByIdAsync(command.UserId);
            if (user is null)
            {
                return Result.Failure(AuthErrors.UserNotFound);
            }

            string newEmail = command.NewEmail;

            // The cancel link is the only way back into an account waiting for deletion, and confirming a
            // change rotates the stamp, which would break that link (ADR-0031).
            if (user.DeletionScheduledAt is not null)
            {
                return Result.Failure(AuthErrors.DeletionAlreadyScheduled);
            }

            bool passwordValid = await _userManager.CheckPasswordAsync(user, command.CurrentPassword);
            if (!passwordValid)
            {
                return Result.Failure(AuthErrors.InvalidCurrentPassword);
            }

            if (string.IsNullOrWhiteSpace(user.Email))
            {
                return Result.Failure(AuthErrors.UserNotFound);
            }

            string currentEmail = user.Email;
            string normalizedNewEmail = _userManager.NormalizeEmail(newEmail);

            if (string.Equals(
                    normalizedNewEmail,
                    _userManager.NormalizeEmail(currentEmail),
                    StringComparison.Ordinal))
            {
                LogSameAddress(_logger, user.Id);
                return Result.Failure(AuthErrors.EmailChangeSameAddress);
            }

            // Last, so a change refused above spends nothing. The budget belongs to the new address's
            // inbox, whichever account asks (ADR-0057). A taken or reserved address spends a permit too
            // (#860).
            if (!_recipientThrottle.TryAcquire(MailboxKey.FromNormalizedEmail(normalizedNewEmail)))
            {
                LogRecipientThrottled(_logger, user.Id, newEmail.MaskEmail());
                return Result.Failure(AuthErrors.EmailChangeRecipientThrottled);
            }

            _outboxWriter.Enqueue(new EmailChangeRequested(user.Id, currentEmail, newEmail));
            _securityEvents.Record(_securityEvents.Describe(
                user.Id,
                SecurityEventKind.EmailChangeRequested,
                SecurityEventActor.PasswordHolder,
                currentEmail,
                newEmail));
            await _db.SaveChangesAsync(cancellationToken);

            LogChangeRequested(
                _logger, user.Id, currentEmail.MaskEmail(), newEmail.MaskEmail(), command.IpAddress, command.UserAgent);

            return Result.Success();
        }

        [LoggerMessage(EventId = EventIds.EmailChangeRequested, Level = LogLevel.Information, Message = "E-mail change requested for user {UserId}: {CurrentEmail} -> {NewEmail}. IP: {IpAddress}, UserAgent: {UserAgent}")]
        private static partial void LogChangeRequested(ILogger logger, Guid userId, string currentEmail, string newEmail, string? ipAddress, string? userAgent);

        [LoggerMessage(EventId = EventIds.EmailChangeSameAddress, Level = LogLevel.Information, Message = "E-mail change refused for user {UserId}: the new address is the current one")]
        private static partial void LogSameAddress(ILogger logger, Guid userId);

        [LoggerMessage(EventId = EventIds.EmailChangeRecipientThrottled, Level = LogLevel.Warning, Message = "E-mail change refused for user {UserId}: the send budget of the inbox of {NewEmail} is spent")]
        private static partial void LogRecipientThrottled(ILogger logger, Guid userId, string newEmail);

        [LoggerMessage(EventId = EventIds.PasswordConfirmationThrottled, Level = LogLevel.Warning, Message = "E-mail change refused for user {UserId}: the password confirmation budget is spent")]
        private static partial void LogPasswordConfirmationThrottled(ILogger logger, Guid userId);
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("auth/account/change-email", async (
                ChangeEmailRequest request,
                ClaimsPrincipal user,
                HttpContext httpContext,
                ICommandHandler<Command, Result> handler,
                CancellationToken cancellationToken) =>
            {
                string? userId = user.FindUserId();

                if (string.IsNullOrEmpty(userId))
                {
                    return Results.Unauthorized();
                }

                Command command = new(
                    userId,
                    // Trimmed before validation, which rejects whitespace, so a pasted trailing space is
                    // cleaned up. System.Text.Json can bind a JSON null despite the non-nullable type.
                    (request.NewEmail ?? string.Empty).Trim(),
                    request.CurrentPassword,
                    httpContext.Connection.RemoteIpAddress?.ToString(),
                    httpContext.Request.Headers.UserAgent.ToString());

                Result commandResult = await handler.Handle(command, cancellationToken);

                return commandResult.IsFailure
                    ? Results.Problem(commandResult.Error.ToProblemDetails())
                    : Results.Ok();
            })
            .RequireAuthorization()
            // Bounds how much mail one client can send, which neither budget in the handler does.
            .RequireRateLimiting("change-email-limit")
            .WithMetadata(WebsiteVisitorOrigin.Instance)
            .WithName(nameof(RequestEmailChange))
            .WithTags("Account")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}

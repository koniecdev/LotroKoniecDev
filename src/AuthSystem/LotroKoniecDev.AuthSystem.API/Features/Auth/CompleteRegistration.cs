using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Features.Auth;

/// <summary>
/// The page behind the mailed link. The only way to a new account (ADR-0093): the link proved the inbox, so
/// the account starts confirmed.
/// </summary>
internal sealed partial class CompleteRegistration
{
    internal sealed record Command(string Token, string Username, string Password) : ICommand<Result>;

    /// <remarks>
    /// The token has no rule here: an empty one is a dead link like any other unreadable one.
    /// </remarks>
    internal sealed class CommandValidator : AbstractValidator<Command>
    {
        public CommandValidator()
        {
            RuleFor(x => x.Username)
                .NotEmpty().WithMessage("Username is required.")
                .MaximumLength(UsernameConstants.MaxLength)
                    .WithMessage($"Username must not exceed {UsernameConstants.MaxLength} characters.")
                .Matches(UsernameConstants.RegexPattern)
                    .WithMessage("Username may contain only letters and digits, without spaces.");

            RuleFor(x => x.Password).ApplyPasswordRules();
        }
    }

    internal sealed partial class Handler : ICommandHandler<Command, Result>
    {
        private readonly IRegistrationLinkService _registrationLinkService;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly AuthDbContext _db;
        private readonly IValidator<Command> _validator;
        private readonly ILogger<Handler> _logger;

        public async ValueTask<Result> Handle(Command command, CancellationToken cancellationToken)
        {
            // Before the username and the password: a used link has one answer, whatever was typed next to it.
            RegistrationLinkCheck linkCheck = await _registrationLinkService.CheckAsync(command.Token, cancellationToken);
            if (linkCheck is not { Link: { } link })
            {
                return Result.Failure(AuthErrors.InvalidRegistrationToken);
            }

            if (linkCheck.Status is RegistrationLinkStatus.AddressUnavailable)
            {
                return Result.Failure(AuthErrors.UserAlreadyExistsByEmail);
            }

            ValidationResult validationResult = await _validator.ValidateAsync(command, cancellationToken);
            if (!validationResult.IsValid)
            {
                return Result.Failure(validationResult.ToValidationError(nameof(CompleteRegistration)));
            }

            // Outside the transaction: the breach check may take seconds and must not hold a connection.
            ApplicationUser candidate = NewAccount(command, link);
            IdentityResult passwordResult = await ValidatePasswordAsync(candidate, command.Password);
            if (!passwordResult.Succeeded)
            {
                return passwordResult.IsBreachedPassword
                    ? Result.Failure(AuthErrors.PasswordFoundInBreaches)
                    : Result.Failure(AuthErrors.RegistrationFailed(Describe(passwordResult)));
            }

            string passwordHash = _userManager.PasswordHasher.HashPassword(candidate, command.Password);

            // With EnableRetryOnFailure on, EF refuses our own transaction outside an execution strategy,
            // which replays everything from begin to commit.
            IExecutionStrategy executionStrategy = _db.Database.CreateExecutionStrategy();

            return await executionStrategy.ExecuteAsync(async () =>
                await CreateAccountAsync(command, link, passwordHash, cancellationToken));
        }

        public Handler(
            IRegistrationLinkService registrationLinkService,
            UserManager<ApplicationUser> userManager,
            AuthDbContext db,
            IValidator<Command> validator,
            ILogger<Handler> logger)
        {
            _registrationLinkService = registrationLinkService;
            _userManager = userManager;
            _db = db;
            _validator = validator;
            _logger = logger;
        }

        private async Task<Result> CreateAccountAsync(
            Command command,
            RegistrationLink link,
            string passwordHash,
            CancellationToken cancellationToken)
        {
            // After a rollback the change tracker still holds the previous attempt's entities as Added.
            _db.ChangeTracker.Clear();

            await using IDbContextTransaction transaction =
                await _db.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                // Accepted corner case: if CommitAsync's answer is lost after it landed, the replay finds the
                // account it made and answers "address taken", which sends the person to the sign-in page.
                ApplicationUser user = NewAccount(command, link);
                user.PasswordHash = passwordHash;

                // Without a password: the one with a password would run the validators and the breach
                // check again.
                IdentityResult result = await _userManager.CreateAsync(user);
                if (!result.Succeeded)
                {
                    return Result.Failure(MapRefusal(result, link));
                }

                IdentityResult roleResult = await _userManager.AddToRoleAsync(user, AuthConstants.Roles.Translator);
                if (!roleResult.Succeeded)
                {
                    return Result.Failure(AuthErrors.RegistrationFailed(Describe(roleResult)));
                }

                await transaction.CommitAsync(cancellationToken);

                // The translator profile is created on the first authenticated TranslationSystem request
                // (ADR-0002 §7).
                LogRegistered(_logger, user.Id);
                return Result.Success();
            }
            // Any other save error goes up to the execution strategy (#845).
            catch (DbUpdateException ex) when (ex.TakenAccountValueError(_db.Model) is { } lostRaceError)
            {
                LogConcurrentRegistration(_logger, ex, link.Email.MaskEmail());

                // The index that reports first names the value, and nothing promises it is the address. Two
                // links whose addresses differ only in letter case report the username.
                _db.ChangeTracker.Clear();
                ApplicationUser? addressOwner = await _userManager.FindByEmailAsync(link.Email);

                return Result.Failure(addressOwner is null ? lostRaceError : AuthErrors.UserAlreadyExistsByEmail);
            }
        }

        /// <summary>
        /// The address wins over the username: a second send of one link must not say that the name of the
        /// account it just made is taken (#1877).
        /// </summary>
        private Error MapRefusal(IdentityResult result, RegistrationLink link)
        {
            if (result.IsReservedEmail)
            {
                LogReservedAddressRefused(_logger, link.Email.MaskEmail());
                return AuthErrors.UserAlreadyExistsByEmail;
            }

            if (result.Errors.Any(error => error.Code is nameof(IdentityErrorDescriber.DuplicateEmail)))
            {
                LogConcurrentRegistration(_logger, null, link.Email.MaskEmail());
                return AuthErrors.UserAlreadyExistsByEmail;
            }

            return result.Errors.Any(error => error.Code is nameof(IdentityErrorDescriber.DuplicateUserName))
                ? AuthErrors.UserAlreadyExistsByUsername
                : AuthErrors.RegistrationFailed(Describe(result));
        }

        /// <summary>
        /// Written out because <c>UserManager.ValidatePasswordAsync</c> is protected.
        /// </summary>
        private async Task<IdentityResult> ValidatePasswordAsync(ApplicationUser user, string password)
        {
            List<IdentityError> errors = [];
            bool succeeded = true;

            foreach (IPasswordValidator<ApplicationUser> validator in _userManager.PasswordValidators)
            {
                IdentityResult result = await validator.ValidateAsync(_userManager, user, password);
                if (!result.Succeeded)
                {
                    succeeded = false;
                    errors.AddRange(result.Errors);
                }
            }

            return succeeded ? IdentityResult.Success : IdentityResult.Failed([.. errors]);
        }

        private static ApplicationUser NewAccount(Command command, RegistrationLink link) => new()
        {
            UserName = command.Username,
            Email = link.Email,
            EmailConfirmed = true,
            PrivacyPolicyAccepted = true,
            PrivacyPolicyAcceptedDate = link.DocumentsAcceptedAt,
            TermsOfServiceAccepted = true,
            TermsOfServiceAcceptedDate = link.DocumentsAcceptedAt
        };

        private static string Describe(IdentityResult result) =>
            string.Join(", ", result.Errors.Select(error => error.Description));

        [LoggerMessage(EventId = EventIds.RegisterConcurrentRace, Level = LogLevel.Information, Message = "Registration for {Email} lost a race for its address or username")]
        private static partial void LogConcurrentRegistration(ILogger logger, Exception? exception, string email);

        [LoggerMessage(EventId = EventIds.RegisterReservedAddressRefused, Level = LogLevel.Information, Message = "Registration refused for {Email}: the address is still reserved as another account's e-mail-change undo target")]
        private static partial void LogReservedAddressRefused(ILogger logger, string email);

        [LoggerMessage(EventId = EventIds.RegisterCompleted, Level = LogLevel.Information, Message = "User {UserId} registered")]
        private static partial void LogRegistered(ILogger logger, Guid userId);
    }
}

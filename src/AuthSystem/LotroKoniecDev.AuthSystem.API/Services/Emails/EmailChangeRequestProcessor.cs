using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Services.Emails;

/// <summary>
/// Warns the old address, then sends the confirmation link to the new one (ADR-0048).
/// </summary>
/// <remarks>
/// The request never looks the new address up (#860), so this decides: a taken address gets a notice to
/// its owner instead of the link, and a reserved one (#684) gets nothing. The warning goes out first on
/// every branch, so its timing does not tell the requester which branch ran. Safe to run twice: a repeat
/// re-sends with a fresh token.
/// When the account has already moved to another address, the request is settled and nothing is sent.
/// The link is made now, not at the request, so a password change in between would not kill it. That is
/// why any change of the security stamp since the request stops the link (#1799).
/// </remarks>
internal sealed partial class EmailChangeRequestProcessor : IEmailMessageProcessor
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IEmailChangeEmailSender _emailChangeEmailSender;
    private readonly IEmailChangeRevertReservation _revertReservation;
    private readonly IEmailChangeRevertWindow _revertWindow;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EmailChangeRequestProcessor> _logger;

    public EmailChangeRequestProcessor(
        UserManager<ApplicationUser> userManager,
        IEmailChangeEmailSender emailChangeEmailSender,
        IEmailChangeRevertReservation revertReservation,
        IEmailChangeRevertWindow revertWindow,
        TimeProvider timeProvider,
        ILogger<EmailChangeRequestProcessor> logger)
    {
        _userManager = userManager;
        _emailChangeEmailSender = emailChangeEmailSender;
        _revertReservation = revertReservation;
        _revertWindow = revertWindow;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public object? TryDeserialize(ReadOnlySpan<byte> body)
    {
        try
        {
            EmailChangeRequested? message = JsonSerializer.Deserialize<EmailChangeRequested>(body);

            return message is null
                   || message.IdentityUserId == Guid.Empty
                   || string.IsNullOrWhiteSpace(message.CurrentEmail)
                   || string.IsNullOrWhiteSpace(message.NewEmail)
                ? null
                : message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task<Result> ProcessAsync(object message, CancellationToken cancellationToken)
    {
        return ProcessAsync((EmailChangeRequested)message, cancellationToken);
    }

    /// <returns>
    /// Success also when the user is gone or the request is stale (see
    /// <see cref="IEmailMessageProcessor.ProcessAsync"/>).
    /// </returns>
    public async Task<Result> ProcessAsync(EmailChangeRequested message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ApplicationUser? user = await _userManager.FindByIdAsync(message.IdentityUserId.ToString());
        if (user is null)
        {
            LogUserGone(_logger, message.IdentityUserId);
            return Result.Success();
        }

        if (string.IsNullOrWhiteSpace(user.Email))
        {
            LogAddressMissing(_logger, message.IdentityUserId);
            return Result.Success();
        }

        if (!string.Equals(
                _userManager.NormalizeEmail(user.Email),
                _userManager.NormalizeEmail(message.CurrentEmail),
                StringComparison.Ordinal))
        {
            LogStaleRequest(_logger, message.IdentityUserId);
            return Result.Success();
        }

        // Read from this account's own row only, so the warning is the same for a free, a taken and a
        // reserved target (#860).
        DateTimeOffset? earlierUndoEndsAt =
            _revertWindow.IsLiveAt(user.EmailChangeRevertArmedAt, _timeProvider.GetUtcNow())
                ? _revertWindow.ExpiresAt(user.EmailChangeRevertArmedAt)
                : null;

        // The warning first: if only one mail gets through, it has to be this one.
        Result warningResult = await _emailChangeEmailSender.SendChangeRequestedWarningAsync(
            user.Id, message.CurrentEmail, message.NewEmail, earlierUndoEndsAt, cancellationToken);

        if (warningResult.IsFailure)
        {
            LogWarningFailed(_logger, user.Id, warningResult.Error.Message);
            return warningResult;
        }

        // The confirm leg refuses a taken or reserved address anyway, so a link there could never land.
        ApplicationUser? addressOwner = await _userManager.FindByEmailAsync(message.NewEmail);
        if (addressOwner is { Email: { } ownerEmail } && addressOwner.Id != user.Id)
        {
            LogAddressTaken(_logger, user.Id, addressOwner.Id);
            return await _emailChangeEmailSender.SendAddressTakenNoticeAsync(
                addressOwner.Id, ownerEmail, cancellationToken);
        }

        // A reserved address has no account, so there is nobody to tell (#684).
        if (await _revertReservation.IsReservedAsync(message.NewEmail, user.Id, cancellationToken))
        {
            LogAddressReserved(_logger, user.Id);
            return Result.Success();
        }

        // The check and the token read the same loaded user, so a change that lands between them gives a
        // link that is already dead. Loading the user again in between would break that.
        string currentStampDigest = SecurityStampDigest.Of(await _userManager.GetSecurityStampAsync(user));
        if (!string.Equals(message.SecurityStampDigest, currentStampDigest, StringComparison.Ordinal))
        {
            LogAccountChanged(_logger, user.Id);
            return Result.Success();
        }

        string verificationToken = await _userManager.GenerateUserTokenAsync(
            user,
            EmailChangeTokenProvider.ProviderName,
            EmailChangeTokenProvider.PurposeFor(message.NewEmail));

        return await _emailChangeEmailSender.SendVerificationAsync(
            user.Id, message.NewEmail, verificationToken, cancellationToken);
    }

    [LoggerMessage(
        EventId = EventIds.EmailChangeDispatchUserGone,
        Level = LogLevel.Information,
        Message = "Skipping e-mail change messages for user {UserId}: the account no longer exists")]
    private static partial void LogUserGone(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = EventIds.EmailChangeDispatchStaleRequest,
        Level = LogLevel.Information,
        Message = "Skipping e-mail change messages for user {UserId}: the account already moved to another address")]
    private static partial void LogStaleRequest(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = EventIds.EmailChangeDispatchAddressMissing,
        Level = LogLevel.Warning,
        Message = "Skipping e-mail change messages for user {UserId}: the account carries no e-mail address")]
    private static partial void LogAddressMissing(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = EventIds.EmailChangeDispatchAddressTaken,
        Level = LogLevel.Information,
        Message = "No e-mail change link for user {UserId}: the new address belongs to user {OwnerUserId}, who gets a notice instead")]
    private static partial void LogAddressTaken(ILogger logger, Guid userId, Guid ownerUserId);

    [LoggerMessage(
        EventId = EventIds.EmailChangeDispatchAddressReserved,
        Level = LogLevel.Information,
        Message = "No e-mail change link for user {UserId}: the new address is still reserved as another account's undo target")]
    private static partial void LogAddressReserved(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = EventIds.EmailChangeDispatchAccountChanged,
        Level = LogLevel.Information,
        Message = "No e-mail change link for user {UserId}: the account changed after the request, or the message is older than this check")]
    private static partial void LogAccountChanged(ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = EventIds.EmailChangeDispatchWarningFailed,
        Level = LogLevel.Error,
        Message = "Failed to warn the previous address of user {UserId} about a pending e-mail change: {Error}")]
    private static partial void LogWarningFailed(ILogger logger, Guid userId, string error);
}

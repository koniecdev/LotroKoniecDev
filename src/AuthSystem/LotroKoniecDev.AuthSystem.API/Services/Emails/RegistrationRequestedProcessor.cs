using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.Gdpr;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Services.Emails;

/// <summary>
/// Decides what the sign-up form's address gets, so the anonymous request never looks it up (ADR-0093): a
/// free one the "finish registration" link, a taken one the notice to its owner (#860), a reserved one
/// nothing (#684). An erased account's anonymized address gets nothing either, because no mail reaches it.
/// </summary>
/// <remarks>
/// Safe to run twice: a repeat sends one more good link, or the notice when the person finished in between.
/// </remarks>
internal sealed partial class RegistrationRequestedProcessor : IEmailMessageProcessor
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IEmailChangeRevertReservation _revertReservation;
    private readonly RegistrationLinkTokens _registrationLinkTokens;
    private readonly IAccountConfirmationEmailSender _accountConfirmationEmailSender;
    private readonly ILogger<RegistrationRequestedProcessor> _logger;

    /// <returns>
    /// Null also for a payload the relay already cut (<c>{}</c>), so such a message parks.
    /// </returns>
    public object? TryDeserialize(ReadOnlySpan<byte> body)
    {
        try
        {
            RegistrationRequested? message = JsonSerializer.Deserialize<RegistrationRequested>(body);
            return message is null
                   || string.IsNullOrWhiteSpace(message.Email)
                   || message.DocumentsAcceptedAt == default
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
        return ProcessAsync((RegistrationRequested)message, cancellationToken);
    }

    public async Task<Result> ProcessAsync(RegistrationRequested message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ApplicationUser? addressOwner = await _userManager.FindByEmailAsync(message.Email);
        if (addressOwner is not null && ErasedAccounts.Includes(addressOwner))
        {
            LogAddressErased(_logger, addressOwner.Id);
            return Result.Success();
        }

        if (addressOwner is { Email: { } ownerEmail })
        {
            Result noticeResult = await _accountConfirmationEmailSender.SendRegistrationAttemptedNoticeAsync(
                addressOwner.Id, ownerEmail, cancellationToken);
            if (noticeResult.IsSuccess)
            {
                LogAddressTaken(_logger, message.Email.MaskEmail(), addressOwner.Id);
            }

            return noticeResult;
        }

        if (await _revertReservation.IsReservedAsync(message.Email, null, cancellationToken))
        {
            LogAddressReserved(_logger, message.Email.MaskEmail());
            return Result.Success();
        }

        // Created now, not at the form, so the 24 hours start with the mail.
        string token = _registrationLinkTokens.Create(message.Email, message.DocumentsAcceptedAt);

        Result sendResult = await _accountConfirmationEmailSender.SendRegistrationLinkAsync(
            message.Email, token, cancellationToken);
        if (sendResult.IsSuccess)
        {
            LogLinkSent(_logger, message.Email.MaskEmail());
        }

        return sendResult;
    }

    public RegistrationRequestedProcessor(
        UserManager<ApplicationUser> userManager,
        IEmailChangeRevertReservation revertReservation,
        RegistrationLinkTokens registrationLinkTokens,
        IAccountConfirmationEmailSender accountConfirmationEmailSender,
        ILogger<RegistrationRequestedProcessor> logger)
    {
        _userManager = userManager;
        _revertReservation = revertReservation;
        _registrationLinkTokens = registrationLinkTokens;
        _accountConfirmationEmailSender = accountConfirmationEmailSender;
        _logger = logger;
    }

    [LoggerMessage(
        EventId = EventIds.RegistrationLinkSent,
        Level = LogLevel.Information,
        Message = "Registration link sent to {Email}")]
    private static partial void LogLinkSent(ILogger logger, string email);

    [LoggerMessage(
        EventId = EventIds.RegistrationAddressTaken,
        Level = LogLevel.Information,
        Message = "No registration link for {Email}: the address belongs to user {OwnerUserId}, who got a notice instead")]
    private static partial void LogAddressTaken(ILogger logger, string email, Guid ownerUserId);

    [LoggerMessage(
        EventId = EventIds.RegistrationAddressReserved,
        Level = LogLevel.Information,
        Message = "No registration link for {Email}: the address is still reserved as another account's undo target")]
    private static partial void LogAddressReserved(ILogger logger, string email);

    [LoggerMessage(
        EventId = EventIds.RegistrationAddressErased,
        Level = LogLevel.Information,
        Message = "No registration mail: the typed address is the anonymized one of erased user {UserId}")]
    private static partial void LogAddressErased(ILogger logger, Guid userId);
}

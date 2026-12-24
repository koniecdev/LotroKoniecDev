using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Services.Emails;

/// <summary>
/// The two messages to the old mailbox make a stolen password recoverable (ADR-0048), so neither is
/// optional.
/// </summary>
internal interface IEmailChangeEmailSender
{
    /// <summary>To the new address: the link that applies the change.</summary>
    Task<Result> SendVerificationAsync(
        Guid userId,
        string newEmail,
        string verificationToken,
        CancellationToken cancellationToken);

    /// <summary>
    /// To the owner of an account at the new address, instead of the link: somebody asked to move another
    /// account to this address, and nothing changed (#860).
    /// </summary>
    Task<Result> SendAddressTakenNoticeAsync(
        Guid ownerUserId,
        string ownerEmail,
        CancellationToken cancellationToken);

    /// <summary>
    /// To the old address, while the change is still pending: somebody asked to move this account.
    /// </summary>
    /// <remarks>
    /// While the undo of an earlier change works, this change sends no link of its own. Then
    /// <paramref name="earlierUndoEndsAt"/> says when that undo ends, and the mail points at the earlier
    /// link and says that a move back to that address ends it at once. With null the mail promises a link.
    /// </remarks>
    Task<Result> SendChangeRequestedWarningAsync(
        Guid userId,
        string currentEmail,
        string newEmail,
        DateTimeOffset? earlierUndoEndsAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// To the new address, after the change: this is now your login. It mentions the undo link only when
    /// this change sent one to the previous address.
    /// </summary>
    Task<Result> SendChangedNoticeAsync(
        Guid userId,
        string newEmail,
        string previousEmail,
        bool undoLinkSent,
        CancellationToken cancellationToken);

    /// <summary>
    /// To the old address, after the change: it happened, and here is the link that undoes it.
    /// </summary>
    Task<Result> SendChangedNoticeWithRevertAsync(
        Guid userId,
        string previousEmail,
        string newEmail,
        string revertToken,
        TimeSpan revertWindow,
        CancellationToken cancellationToken);
}

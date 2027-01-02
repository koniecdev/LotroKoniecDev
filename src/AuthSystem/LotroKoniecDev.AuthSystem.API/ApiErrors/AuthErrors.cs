using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;

namespace LotroKoniecDev.AuthSystem.API.ApiErrors;

internal static class AuthErrors
{
    public static Error UserAlreadyExistsByEmail =>
        new("Auth.UserAlreadyExistsByEmail",
            "A user with this email address already exists.",
            TypeOfError.DataConflict);

    public static Error UserAlreadyExistsByUsername =>
        new("Auth.UserAlreadyExistsByUsername",
            "A user with this username already exists.",
            TypeOfError.DataConflict);

    public static Error RegistrationMailboxThrottled =>
        new("Auth.RegistrationMailboxThrottled",
            "Too many registration attempts for this inbox recently. Try again in a quarter of an hour.",
            TypeOfError.TooManyRequests);

    public static Error InvalidRegistrationToken =>
        new("Auth.InvalidRegistrationToken",
            "The registration link is invalid or has expired.",
            TypeOfError.Validation);

    public static Error RegistrationFailed(string details) =>
        new("Auth.RegistrationFailed",
            details,
            TypeOfError.Validation);

    public static Error UserNotFound =>
        new("Auth.UserNotFound",
            "User not found.",
            TypeOfError.NotFound);

    public static Error AccountListPageInvalid =>
        new("Auth.AccountListPageInvalid",
            "The page number must be 1 or more.",
            TypeOfError.Validation);

    public static Error ReviewerRoleNotAllowed =>
        new("Auth.ReviewerRoleNotAllowed",
            "The Reviewer role can be given only to a translator account that is not an admin and has no deletion scheduled.",
            TypeOfError.DataConflict);

    public static Error ReviewerRoleChangeFailed =>
        new("Auth.ReviewerRoleChangeFailed",
            "The Reviewer role could not be changed. Try again.",
            TypeOfError.Failure);

    public static Error InvalidPasswordResetToken =>
        new("Auth.InvalidPasswordResetToken",
            "The password reset token is invalid or has expired.",
            TypeOfError.Validation);

    public static Error PasswordResetFailed(string details) =>
        new("Auth.PasswordResetFailed",
            details,
            TypeOfError.Validation);

    public static Error InvalidCurrentPassword =>
        new("Auth.InvalidCurrentPassword",
            "The current password is incorrect.",
            TypeOfError.Validation);

    public static Error PasswordFoundInBreaches =>
        new("Auth.PasswordFoundInBreaches",
            "This password appears in known data breaches. Choose a different one.",
            TypeOfError.Validation);

    public static Error PasswordConfirmationThrottled =>
        new("Auth.PasswordConfirmationThrottled",
            "Too many password confirmations for this account. Try again in a quarter of an hour.",
            TypeOfError.TooManyRequests);

    public static Error EmailChangeRecipientThrottled =>
        new("Auth.EmailChangeRecipientThrottled",
            "Too many e-mail change links were sent to this address recently. Try again in a quarter of an hour.",
            TypeOfError.TooManyRequests);

    public static Error ExportPasswordRequired =>
        new("Auth.ExportPasswordRequired",
            "The current password is required to download the data export.",
            TypeOfError.Validation);

    public static Error PasswordChangeFailed(string details) =>
        new("Auth.PasswordChangeFailed",
            details,
            TypeOfError.Validation);

    public static Error InvalidEmailConfirmationToken =>
        new("Auth.InvalidEmailConfirmationToken",
            "The email confirmation token is invalid or has expired.",
            TypeOfError.Validation);

    public static Error EmailConfirmationFailed(string details) =>
        new("Auth.EmailConfirmationFailed",
            details,
            TypeOfError.Validation);

    public static Error AccountDeletionFailed(string details) =>
        new("Auth.AccountDeletionFailed",
            details,
            TypeOfError.Failure);

    public static Error DeletionAlreadyScheduled =>
        new("Auth.DeletionAlreadyScheduled",
            "Account deletion is already scheduled.",
            TypeOfError.DataConflict);

    public static Error DeletionScheduleThrottled =>
        new("Auth.DeletionScheduleThrottled",
            "Account deletion was scheduled too many times recently. Try again in an hour.",
            TypeOfError.TooManyRequests);

    public static Error DeletionSchedulingFailed =>
        new("Auth.DeletionSchedulingFailed",
            "Account deletion could not be scheduled. Your account remains unchanged. " +
            "Please try again later or contact support.",
            TypeOfError.Failure);

    public static Error InvalidCancelDeletionToken =>
        new("Auth.InvalidCancelDeletionToken",
            "The cancellation link is invalid or has expired.",
            TypeOfError.Validation);

    public static Error CancelDeletionFailed(string details) =>
        new("Auth.CancelDeletionFailed",
            details,
            TypeOfError.Failure);

    public static Error InvalidEmailChangeToken =>
        new("Auth.InvalidEmailChangeToken",
            "The email change link is invalid or has expired.",
            TypeOfError.Validation);

    public static Error EmailChangeSameAddress =>
        new("Auth.EmailChangeSameAddress",
            "The new email address is the same as the current one.",
            TypeOfError.Validation);

    public static Error EmailChangeFailed(string details) =>
        new("Auth.EmailChangeFailed",
            details,
            TypeOfError.Failure);
}

namespace LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;

/// <summary>
/// The names the trail sends on the wire, so the website can label them without seeing the stored type.
/// A parity test keeps them equal to the sign-in server's own names.
/// </summary>
public static class SecurityEventNames
{
    public static class Kinds
    {
        public const string AccountCreated = "AccountCreated";
        public const string EmailConfirmed = "EmailConfirmed";
        public const string SignInSucceeded = "SignInSucceeded";
        public const string SignInRefused = "SignInRefused";
        public const string LockoutStarted = "LockoutStarted";
        public const string PasswordChanged = "PasswordChanged";
        public const string PasswordResetRequested = "PasswordResetRequested";
        public const string PasswordResetCompleted = "PasswordResetCompleted";
        public const string EmailChangeRequested = "EmailChangeRequested";
        public const string EmailChangeConfirmed = "EmailChangeConfirmed";
        public const string EmailChangeReverted = "EmailChangeReverted";
        public const string DeletionScheduled = "DeletionScheduled";
        public const string DeletionCancelled = "DeletionCancelled";
        public const string DeletionFinalized = "DeletionFinalized";
        public const string DataExportDownloaded = "DataExportDownloaded";
        public const string DataExportRefused = "DataExportRefused";
    }

    public static class Actors
    {
        public const string Visitor = "Visitor";
        public const string SignedInUser = "SignedInUser";
        public const string PasswordHolder = "PasswordHolder";
        public const string MailLinkHolder = "MailLinkHolder";
        public const string System = "System";
    }

    public static class Reasons
    {
        public const string WrongPassword = "WrongPassword";
        public const string NoPassword = "NoPassword";
        public const string DeletionScheduled = "DeletionScheduled";
    }
}

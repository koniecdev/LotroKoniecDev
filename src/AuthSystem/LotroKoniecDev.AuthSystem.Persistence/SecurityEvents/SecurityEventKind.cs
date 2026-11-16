namespace LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

/// <summary>
/// The closed list of events the owner agreed to record (spec 0015). Stored by name, so a new kind is a
/// new name and an old row keeps its meaning.
/// </summary>
public enum SecurityEventKind
{
    Unset,
    AccountCreated,
    EmailConfirmed,

    /// <summary>
    /// The password was verified at sign-in and the session is about to be made (ADR-0075 §2).
    /// </summary>
    SignInSucceeded,

    SignInRefused,
    LockoutStarted,
    PasswordChanged,
    PasswordResetRequested,
    PasswordResetCompleted,
    EmailChangeRequested,
    EmailChangeConfirmed,
    EmailChangeReverted,
    DeletionScheduled,
    DeletionCancelled,
    DeletionFinalized,
    DataExportDownloaded,
    DataExportRefused
}

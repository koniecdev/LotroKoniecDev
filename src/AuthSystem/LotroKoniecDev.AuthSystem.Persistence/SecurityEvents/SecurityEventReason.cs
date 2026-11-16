namespace LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

public enum SecurityEventReason
{
    Unset,
    WrongPassword,
    NoPassword,

    /// <summary>
    /// A sign-in refused while the account waits for deletion: such a refusal never counts toward the
    /// lockout (#861), so the admin needs to tell it apart.
    /// </summary>
    DeletionScheduled
}

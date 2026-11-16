namespace LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

/// <summary>
/// What the person who caused the event had proved, which is all the server knows about who they were.
/// </summary>
public enum SecurityEventActor
{
    Unset,

    /// <summary>
    /// Proved nothing yet: a registration, a reset request or a wrong password.
    /// </summary>
    Visitor,

    /// <summary>
    /// Held a valid access token of the account but did not prove the password.
    /// </summary>
    SignedInUser,

    PasswordHolder,

    /// <summary>
    /// Opened a link mailed to the account.
    /// </summary>
    MailLinkHolder,

    System
}

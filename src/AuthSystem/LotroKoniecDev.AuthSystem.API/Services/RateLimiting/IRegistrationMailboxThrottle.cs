namespace LotroKoniecDev.AuthSystem.API.Services.RateLimiting;

/// <summary>
/// Sign-up mails per inbox: one inbox reads every <c>+tag</c> and Gmail dot spelling of its address, so a
/// limit per address would let a stranger flood it (ADR-0057).
/// </summary>
internal interface IRegistrationMailboxThrottle
{
    bool TryAcquire(MailboxKey mailbox);
}

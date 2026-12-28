namespace LotroKoniecDev.AuthSystem.Infrastructure;

/// <summary>
/// Event ID ranges: TranslationSystem 1000-1999, AuthSystem 2000-2999, Shared 3000-3999.
/// </summary>
internal static class EventIds
{
    // Email (3100–3199)
    public const int EmailTransportError = 3100;
    public const int EmailUnexpectedError = 3101;
    public const int EmailAuthenticationError = 3102;
    public const int EmailDisconnectWarning = 3103;
    public const int EmailSent = 3104;

    // Messaging (3200–3299)
    public const int BrokerConnected = 3200;
    public const int BrokerMessagePublished = 3201;
    public const int BrokerTeardownWarning = 3202;

    // Pwned Passwords (3300–3399)
    public const int PwnedPasswordsUnexpectedStatus = 3300;
    public const int PwnedPasswordsUnreachable = 3301;
    public const int PwnedPasswordsTimedOut = 3302;
    public const int PwnedPasswordsUnreadableAnswer = 3303;
}

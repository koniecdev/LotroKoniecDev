namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

internal enum RegistrationLinkStatus
{
    /// <summary>
    /// Changed, foreign or expired. Nothing about the address may be said.
    /// </summary>
    Invalid,

    /// <summary>
    /// An account has the address, or it is reserved for an undo link (#684).
    /// </summary>
    AddressUnavailable,

    Usable
}

/// <param name="Link">Set unless the link is <see cref="RegistrationLinkStatus.Invalid"/>.</param>
internal sealed record RegistrationLinkCheck(RegistrationLinkStatus Status, RegistrationLink? Link);

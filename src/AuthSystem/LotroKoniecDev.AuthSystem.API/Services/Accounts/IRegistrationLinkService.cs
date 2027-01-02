namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <summary>
/// One answer to "can this link still make an account?" for the page and the handler (ADR-0093).
/// </summary>
internal interface IRegistrationLinkService
{
    Task<RegistrationLinkCheck> CheckAsync(string? token, CancellationToken cancellationToken);
}

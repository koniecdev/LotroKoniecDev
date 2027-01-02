using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <inheritdoc />
/// <remarks>
/// The token comes first, and it proves that the caller reads the inbox. So the account lookup behind it
/// tells nobody else anything and needs no time floor.
/// </remarks>
internal sealed class RegistrationLinkService : IRegistrationLinkService
{
    private readonly RegistrationLinkTokens _tokens;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IEmailChangeRevertReservation _revertReservation;

    public async Task<RegistrationLinkCheck> CheckAsync(string? token, CancellationToken cancellationToken)
    {
        RegistrationLink? link = _tokens.Read(token);
        if (link is null)
        {
            return new RegistrationLinkCheck(RegistrationLinkStatus.Invalid, null);
        }

        bool isUnavailable = await _userManager.FindByEmailAsync(link.Email) is not null
                             || await _revertReservation.IsReservedAsync(link.Email, null, cancellationToken);

        return new RegistrationLinkCheck(
            isUnavailable ? RegistrationLinkStatus.AddressUnavailable : RegistrationLinkStatus.Usable,
            link);
    }

    public RegistrationLinkService(
        RegistrationLinkTokens tokens,
        UserManager<ApplicationUser> userManager,
        IEmailChangeRevertReservation revertReservation)
    {
        _tokens = tokens;
        _userManager = userManager;
        _revertReservation = revertReservation;
    }
}

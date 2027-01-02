using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.API.Settings;

namespace LotroKoniecDev.AuthSystem.API.Services.Emails;

internal interface IRegistrationLinkFactory
{
    string Create(string token);
}

/// <summary>
/// The link holds only the token. The return address of the sign-up form stays out of the mail, because a
/// stranger can start a registration for somebody else's inbox.
/// </summary>
internal sealed class RegistrationLinkFactory : IRegistrationLinkFactory
{
    private const string PagePath = "/Account/CompleteRegistration";

    private readonly LinkGenerator _linkGenerator;
    private readonly string _scheme;
    private readonly HostString _host;

    public string Create(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        return _linkGenerator.GetUriByPage(
                   page: PagePath,
                   handler: null,
                   values: new { token },
                   scheme: _scheme,
                   host: _host)
               ?? throw new InvalidOperationException(
                   $"Could not create the '{PagePath}' link. Ensure the Razor Page is registered.");
    }

    public RegistrationLinkFactory(LinkGenerator linkGenerator, IOptions<OpenIddictSettings> openIddictSettings)
    {
        _linkGenerator = linkGenerator;

        // From the configured issuer, never from the request's Host header, so a faked Host cannot change
        // the link we mail.
        Uri issuer = new(openIddictSettings.Value.Issuer, UriKind.Absolute);
        _scheme = issuer.Scheme;
        _host = HostString.FromUriComponent(issuer);
    }
}

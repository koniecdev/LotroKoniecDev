using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

namespace LotroKoniecDev.Frontend.Components.Pages.Install;

/// <summary>
/// The install page's download button (#1650). It sends the browser straight to the newest signed installer
/// on GitHub, so the player sees only a download and never a GitHub page (owner decision 1 of 2026-12-15).
/// </summary>
internal static class InstallEndpointsExtensions
{
    internal const string PagePath = "/instalacja";

    internal const string DownloadPath = "/download/installer";

    internal const string UnavailableQueryKey = "pobieranie";

    internal const string UnavailableQueryValue = "niedostepne";

    extension(IEndpointRouteBuilder endpoints)
    {
        public IEndpointRouteBuilder MapInstallEndpoints()
        {
            endpoints.MapGet(DownloadPath, DownloadInstallerAsync)
                .AllowAnonymous();

            return endpoints;
        }
    }

    /// <summary>
    /// With nothing to offer, it goes back to the install page with a notice. Never a 503: the status pages
    /// send that one to the sign-in notice. Internal so a unit test can call it without a web host.
    /// </summary>
    internal static async Task<IResult> DownloadInstallerAsync(
        DesktopInstallerLocator locator,
        CancellationToken cancellationToken)
    {
        Uri? installer = await locator.FindInstallerAsync(cancellationToken);

        return installer is null
            ? Results.Redirect($"{PagePath}?{UnavailableQueryKey}={UnavailableQueryValue}")
            : Results.Redirect(installer.AbsoluteUri);
    }
}

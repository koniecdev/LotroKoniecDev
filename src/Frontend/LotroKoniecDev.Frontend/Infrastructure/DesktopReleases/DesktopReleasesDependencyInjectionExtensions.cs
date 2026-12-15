using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;

public static class DesktopReleasesDependencyInjectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddDesktopInstallerLocator()
        {
            // GitHub is a third party: no caller key, no token and no retry. The client starts on
            // CreatePrimaryHandler like every other one, so it follows no redirect. GitHub refuses a call with
            // no User-Agent.
            services.AddHttpClient(DesktopInstallerLocator.HttpClientName, client =>
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LotroKoniecDev-Website", "1.0")));

            services.TryAddSingleton(TimeProvider.System);
            services.AddSingleton<DesktopInstallerLocator>();

            return services;
        }
    }
}

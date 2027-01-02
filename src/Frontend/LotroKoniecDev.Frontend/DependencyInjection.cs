using System.Reflection;
using FluentValidation;
using LotroKoniecDev.Frontend.Components.Pages.Account;
using LotroKoniecDev.Frontend.Components.Pages.AccountAdministration;
using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Components.Pages.Dashboard;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.Frontend.Components.Pages.GameVersions;
using LotroKoniecDev.Frontend.Components.Pages.Glossary;
using LotroKoniecDev.Frontend.Components.Pages.Home;
using LotroKoniecDev.Frontend.Components.Pages.ImportExport;
using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.Auth;
using LotroKoniecDev.Frontend.Infrastructure.Auth.DeadSession;
using LotroKoniecDev.Frontend.Infrastructure.Compression;
using LotroKoniecDev.Frontend.Infrastructure.DesktopReleases;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;

namespace LotroKoniecDev.Frontend;

public static class DependencyInjection
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddFrontend()
        {
            services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly(), includeInternalTypes: true);

            services.AddAntiforgery(options => options.Cookie.Path = "/");

            services.AddPageCompression();

            services.AddHttpClientDefaults();
            services.AddHttpClients();
            services.AddDeadSessionRegistry();
            services.AddDiscoveryCache();
            services.AddFrontendAuthentication();
            services.AddDesktopInstallerLocator();

            services.AddScoped<TranslationListLoader>();
            services.AddScoped<TranslationEditorLoader>();
            services.AddScoped<DashboardStatsLoader>();
            services.AddScoped<HomeProgressLoader>();
            services.AddScoped<ImportExportLoader>();
            services.AddSingleton<ImportSummaryRedirect>();
            services.AddScoped<GameVersionsLoader>();
            services.AddScoped<GlossaryLoader>();
            services.AddScoped<CatalogLoader>();
            services.AddScoped<AccountLoader>();
            services.AddScoped<AccountAdministrationLoader>();

            return services;
        }
    }
}

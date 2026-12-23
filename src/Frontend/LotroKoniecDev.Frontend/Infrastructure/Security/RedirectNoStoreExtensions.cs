namespace LotroKoniecDev.Frontend.Infrastructure.Security;

internal static class RedirectNoStoreExtensions
{
    extension(IApplicationBuilder app)
    {
        public IApplicationBuilder UseNoStoreOnRedirects()
        {
            app.UseMiddleware<RedirectNoStoreMiddleware>();
            return app;
        }
    }
}

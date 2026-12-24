namespace LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;

internal static class SilentSignInExtensions
{
    extension(IApplicationBuilder app)
    {
        public IApplicationBuilder UseSilentSignIn()
        {
            app.UseMiddleware<SilentSignInMiddleware>();
            return app;
        }
    }
}

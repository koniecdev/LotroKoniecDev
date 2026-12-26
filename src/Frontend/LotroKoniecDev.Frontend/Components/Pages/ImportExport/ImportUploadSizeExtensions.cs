namespace LotroKoniecDev.Frontend.Components.Pages.ImportExport;

internal static class ImportUploadSizeExtensions
{
    extension(IApplicationBuilder app)
    {
        public IApplicationBuilder UseImportUploadSize()
        {
            app.UseMiddleware<ImportUploadSizeMiddleware>();
            return app;
        }
    }
}

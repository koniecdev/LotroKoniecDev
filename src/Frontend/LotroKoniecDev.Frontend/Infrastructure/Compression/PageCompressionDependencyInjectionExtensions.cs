using System.IO.Compression;
using System.Net.Mime;
using Microsoft.AspNetCore.ResponseCompression;

namespace LotroKoniecDev.Frontend.Infrastructure.Compression;

public static class PageCompressionDependencyInjectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddPageCompression()
        {
            // Before AddResponseCompression, which adds the framework's own provider only when there is none.
            services.AddSingleton<IResponseCompressionProvider, PageCompressionProvider>();

            services.AddResponseCompression(options =>
            {
                options.EnableForHttps = true;
                options.Providers.Add<BrotliCompressionProvider>();
                options.Providers.Add<GzipCompressionProvider>();

                // Pages only. The static files have compressed copies from the build, and the translation
                // file keeps the length that the browser's progress bar needs.
                options.MimeTypes = [MediaTypeNames.Text.Html];
            });

            // A page goes out in parts. Brotli's default, fastest level packs each part almost without the
            // ones before it, and a list of 100 rows is then twice as big.
            services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
            services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);

            return services;
        }
    }
}

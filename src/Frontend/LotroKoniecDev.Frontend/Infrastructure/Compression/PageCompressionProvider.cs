using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.Frontend.Infrastructure.Compression;

/// <summary>
/// Decides which pages are compressed (#1568). The framework's own provider alone would compress a page for
/// every site that asks, and would leave every streamed page plain.
/// </summary>
internal sealed class PageCompressionProvider : ResponseCompressionProvider
{
    private const string FetchSiteHeader = "Sec-Fetch-Site";
    private const string SameOrigin = "same-origin";
    private const string OpenedDirectly = "none";
    private const string NotEncoded = "identity";

    public override bool ShouldCompressResponse(HttpContext context)
    {
        // BREACH: another site could read a text on the page from the sizes of its answers (#1568). The rule
        // holds only together with the opener policy in SecurityHeadersMiddleware.
        if (context.Request.Headers[FetchSiteHeader].ToString() is not (SameOrigin or OpenedDirectly))
        {
            return false;
        }

        // Blazor writes it on a page that still waits for its data, for servers that hold a stream back. None
        // stands before us, and the base skips every answer with an encoding.
        if (context.Response.Headers[HeaderNames.ContentEncoding].ToString() is NotEncoded)
        {
            context.Response.Headers.Remove(HeaderNames.ContentEncoding);
        }

        return base.ShouldCompressResponse(context);
    }

    public PageCompressionProvider(IServiceProvider services, IOptions<ResponseCompressionOptions> options)
        : base(services, options)
    {
    }
}

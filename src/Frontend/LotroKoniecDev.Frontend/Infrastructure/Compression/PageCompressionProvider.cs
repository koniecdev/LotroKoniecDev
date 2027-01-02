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
        // BREACH: the size of a compressed page can give away a text on it, such as an e-mail address, to a
        // site that loads the page many times with its own guesses in the address. So only our own site and
        // the person get a compressed page. The opener policy in SecurityHeadersMiddleware is the other half:
        // without it, a site with our page in a popup could make Blazor's script ask for the page again.
        if (context.Request.Headers[FetchSiteHeader].ToString() is not (SameOrigin or OpenedDirectly))
        {
            return false;
        }

        // Blazor writes it on a page that still waits for its data, against servers that hold a stream back.
        // The base skips every answer with an encoding. Our compression flushes each part, so nothing waits.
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

using System.IO.Compression;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.Frontend.Tests.Integration.Shared;

/// <summary>Asks for a page as a browser does, and reads the compressed answer.</summary>
public static class CompressedPage
{
    public const string FetchSiteHeader = "Sec-Fetch-Site";
    public const string OwnSite = "same-origin";

    /// <summary>Without <paramref name="fetchSite"/>, the request is one of a tool that is no browser.</summary>
    public static HttpRequestMessage AskFor(HttpRequestMessage request, string encoding, string? fetchSite = OwnSite)
    {
        ArgumentNullException.ThrowIfNull(request);

        request.Headers.Add(HeaderNames.AcceptEncoding, encoding);
        if (fetchSite is not null)
        {
            request.Headers.Add(FetchSiteHeader, fetchSite);
        }

        return request;
    }

    public static async Task<StreamReader> OpenAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        string encoding = string.Join(", ", response.Content.Headers.ContentEncoding);
        Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);

        return encoding switch
        {
            "br" => new StreamReader(new BrotliStream(body, CompressionMode.Decompress)),
            "gzip" => new StreamReader(new GZipStream(body, CompressionMode.Decompress)),
            _ => throw new InvalidOperationException($"The page came with the encoding '{encoding}'.")
        };
    }
}

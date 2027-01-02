using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Compression;

/// <summary>
/// The website's pages come compressed, the streamed ones part by part, and stay plain for another site
/// (#1568).
/// </summary>
public sealed class PageCompressionTests : IClassFixture<ProductionFrontendFactory>
{
    private const string PublicPage = "/regulamin";
    private const string EndOfThePage = "</html>";
    private const string TranslationFile = "620756992||1003||Witaj.||NULL||NULL||1||0000000000000000\n";

    private readonly ProductionFrontendFactory _factory;

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task Get_TheListWhileItsDataLoads_SendsTheFirstPartCompressedAndThenTheRow(string encoding)
    {
        // Arrange
        TaskCompletionSource data = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using OneRowTranslationSystem translationSystem = new() { HeldUntil = data.Task };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using HttpClient client = CreateClient(host);
        using HttpRequestMessage request = CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, "/translations"), encoding);
        request.Headers.Add("Cookie", $"{SignedInSession.CookieName}={SignedInSession.ProtectedTicket(host)}");
        // Only a guard against a hung run: the first part comes long before it.
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        string[] encodings;
        string firstPart;
        string rest;

        try
        {
            // Act
            using HttpResponseMessage response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            encodings = [.. response.Content.Headers.ContentEncoding];
            using StreamReader body = await CompressedPage.OpenAsync(response, timeout.Token);
            firstPart = await StreamedPage.ReadUntilAsync(body, "loading-indicator", timeout.Token);
            data.SetResult();
            rest = await body.ReadToEndAsync(timeout.Token);
        }
        finally
        {
            data.TrySetResult();
        }

        // Assert
        encodings.ShouldBe([encoding]);
        firstPart.ShouldNotContain($"row-{OneRowTranslationSystem.RowId}");
        rest.ShouldContain("<blazor-ssr>");
        rest.ShouldContain($"id=\"row-{OneRowTranslationSystem.RowId}\"");
    }

    [Theory]
    [InlineData(PublicPage, HttpStatusCode.OK, "br")]
    [InlineData(PublicPage, HttpStatusCode.OK, "gzip")]
    [InlineData("/no-such-page", HttpStatusCode.NotFound, "br")]
    [InlineData("/no-such-page", HttpStatusCode.NotFound, "gzip")]
    public async Task Get_APageThatDoesNotStream_ComesCompressed(string path, HttpStatusCode expectedStatus, string encoding)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, path), encoding));
        using StreamReader body = await CompressedPage.OpenAsync(response, CancellationToken.None);

        // Assert
        response.StatusCode.ShouldBe(expectedStatus);
        response.Content.Headers.ContentEncoding.ShouldBe([encoding]);
        (await body.ReadToEndAsync()).ShouldContain(EndOfThePage);
    }

    /// <summary>A page goes out in parts, and a weak level packs each part almost alone.</summary>
    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task Get_APageSentInParts_IsAboutAsSmallAsInOnePiece(string encoding)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, PublicPage), encoding));
        byte[] sent = await response.Content.ReadAsByteArrayAsync();
        using StreamReader body = await CompressedPage.OpenAsync(response, CancellationToken.None);
        int inOnePiece = SizeInOnePiece(await body.ReadToEndAsync(), encoding);

        // Assert: the framework's default level gives 1.24 with br and 1.34 with gzip here.
        ((double)sent.Length / inOnePiece).ShouldBeLessThan(1.1);
    }

    [Fact]
    public async Task Get_APageThePersonOpenedDirectly_ComesCompressed()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, PublicPage), "br", fetchSite: "none"));

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
    }

    /// <summary>A browser takes both with no preference, so the order of our providers decides.</summary>
    [Fact]
    public async Task Get_APageForABrowserThatTakesGzipAndBrotli_ComesInBrotli()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, PublicPage), "gzip, deflate, br, zstd"));

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
    }

    [Fact]
    public async Task Get_ACompressedPage_TellsTheBrowserToCutItsOpener()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, PublicPage), "br"));

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
        response.Headers.GetValues("Cross-Origin-Opener-Policy").ShouldBe(["same-origin"]);
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    public async Task Get_APageAnotherSiteStarted_StaysPlain(string fetchSite)
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, PublicPage), "br", fetchSite));

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBeEmpty();
        (await response.Content.ReadAsStringAsync()).ShouldContain(EndOfThePage);
    }

    /// <summary>A streamed page has a path of its own, because Blazor already wrote an encoding on it.</summary>
    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    public async Task Get_TheListForAnotherSiteWhileItsDataLoads_StaysPlain(string fetchSite)
    {
        // Arrange
        TaskCompletionSource data = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using OneRowTranslationSystem translationSystem = new() { HeldUntil = data.Task };
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using HttpClient client = CreateClient(host);
        using HttpRequestMessage request = CompressedPage.AskFor(
            new HttpRequestMessage(HttpMethod.Get, "/translations"), "br", fetchSite);
        request.Headers.Add("Cookie", $"{SignedInSession.CookieName}={SignedInSession.ProtectedTicket(host)}");
        // Only a guard against a hung run: the headers come long before it.
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        string[] encodings;
        string page;

        try
        {
            // Act
            using HttpResponseMessage response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            encodings = [.. response.Content.Headers.ContentEncoding];
            data.SetResult();
            page = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        finally
        {
            data.TrySetResult();
        }

        // Assert
        encodings.ShouldBe(["identity"]);
        page.ShouldContain($"id=\"row-{OneRowTranslationSystem.RowId}\"");
    }

    [Fact]
    public async Task Get_APageWithNoSecFetchSite_StaysPlain()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, PublicPage), "br", fetchSite: null));

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBeEmpty();
        (await response.Content.ReadAsStringAsync()).ShouldContain(EndOfThePage);
    }

    [Fact]
    public async Task Get_APageWithNoAcceptEncoding_StaysPlain()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new NotFoundServer());
        using CookieJarBrowser browser = new(host);
        HttpRequestMessage request = new(HttpMethod.Get, PublicPage);
        request.Headers.Add(CompressedPage.FetchSiteHeader, CompressedPage.OwnSite);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(request);

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBeEmpty();
        (await response.Content.ReadAsStringAsync()).ShouldContain(EndOfThePage);
    }

    /// <summary><c>dotnet watch</c> cannot write its reload script into a compressed page.</summary>
    [Fact]
    public async Task Get_APageInDevelopment_StaysPlain()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(
            new NotFoundServer(), builder => builder.UseEnvironment("Development"));
        using CookieJarBrowser browser = new(host);

        // Act
        using HttpResponseMessage response = await browser.SendAsync(
            CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, PublicPage), "br"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.ShouldBeEmpty();
        (await response.Content.ReadAsStringAsync()).ShouldContain(EndOfThePage);
    }

    /// <summary>A test build holds only the gzip copies, and the host finds them only with this call.</summary>
    [Fact]
    public async Task Get_TheStylesheet_KeepsItsBuildTimeCopy()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(
            new NotFoundServer(), builder => builder.UseStaticWebAssets());
        using HttpClient client = CreateClient(host);
        using HttpRequestMessage request = CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, "/layout.css"), "gzip");

        // Act: the length is read before the body, because afterwards the client fills in a missing one.
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        long? length = response.Content.Headers.ContentLength;
        byte[] sent = await response.Content.ReadAsByteArrayAsync();
        using StreamReader file = await CompressedPage.OpenAsync(response, CancellationToken.None);

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBe(["gzip"]);
        sent.ShouldNotBeEmpty();
        response.Headers.ETag.ShouldNotBeNull();
        length.ShouldBe(sent.Length);
        (await file.ReadToEndAsync()).ShouldContain("--font-sans");
    }

    /// <summary>The browser's progress bar needs the length, and a compressed answer has none.</summary>
    [Fact]
    public async Task Get_TheTranslationFile_KeepsItsLengthAndStaysPlain()
    {
        // Arrange
        using WebApplicationFactory<Program> host = CreateHost(new TranslationFileServer());
        using HttpClient client = CreateClient(host);
        using HttpRequestMessage request = CompressedPage.AskFor(new HttpRequestMessage(HttpMethod.Get, "/download/polish.txt"), "br");

        // Act: the length is read before the body, because afterwards the client fills in a missing one.
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        long? length = response.Content.Headers.ContentLength;

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBeEmpty();
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("text/plain");
        length.ShouldBe(TranslationFile.Length);
        (await response.Content.ReadAsStringAsync()).ShouldBe(TranslationFile);
    }

    /// <summary>A secret with the same text in every answer could be guessed from the sizes, so this one must change.</summary>
    [Fact]
    public async Task Get_TheListTwice_GivesAnotherFormTokenEachTime()
    {
        // Arrange
        using OneRowTranslationSystem translationSystem = new();
        using WebApplicationFactory<Program> host = translationSystem.CreateHost(_factory);
        using CookieJarBrowser browser = SignedInSession.OpenBrowser(host);

        // Act
        string first = await browser.ReadAntiforgeryTokenAsync("/translations");
        string second = await browser.ReadAntiforgeryTokenAsync("/translations");

        // Assert
        second.ShouldNotBe(first);
    }

    public PageCompressionTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }

    private WebApplicationFactory<Program> CreateHost(
        HttpMessageHandler translationSystem,
        Action<IWebHostBuilder>? configure = null) =>
        _factory.WithWebHostBuilder(builder =>
        {
            configure?.Invoke(builder);
            builder.ConfigureTestServices(services =>
                services.AddHttpClient(DashboardTranslationSystem.ClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => translationSystem));
        });

    private static int SizeInOnePiece(string page, string encoding)
    {
        using MemoryStream packed = new();
        using (Stream packer = encoding == "br"
            ? new BrotliStream(packed, CompressionLevel.Optimal, leaveOpen: true)
            : new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            packer.Write(Encoding.UTF8.GetBytes(page));
        }

        return (int)packed.Length;
    }

    /// <summary>A client that can read an answer's headers before its body.</summary>
    private static HttpClient CreateClient(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false,
            BaseAddress = new Uri("https://localhost")
        });

    /// <summary>A translation API that has nothing but the players' file.</summary>
    private sealed class TranslationFileServer : HttpMessageHandler
    {
        private const string TmsOrigin = "https://tms.staging.invalid";
        private const string FileHref = $"{TmsOrigin}/advertised/the-file";

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri?.AbsoluteUri switch
            {
                $"{TmsOrigin}/" => StubAnswers.HateoasJson(
                    new DiscoveryResponse("tms") { Links = [new LinkDto(FileHref, Rels.TranslationFile, "GET")] }),
                FileHref => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(TranslationFile, new MediaTypeHeaderValue("text/plain"))
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Import;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Forms;

/// <summary>
/// How big a form each page takes. Only the real web server holds the limit, so these tests run on Kestrel
/// and not on the in-memory server. Most ask first (<c>Expect: 100-continue</c>), so a test sees whether the
/// server wanted the body at all.
/// </summary>
public sealed class FormBodyLimitTests : IClassFixture<FormBodyLimitTests.KestrelFrontendFactory>
{
    private const int LimitOfAnOrdinaryForm = 1024 * 1024;

    /// <summary>One byte more than ASP.NET Core takes for one part of a form by default.</summary>
    private const long SizeOfAGameExport = 128L * 1024 * 1024 + 1;

    private readonly KestrelFrontendFactory _factory;

    [Theory]
    [InlineData("/")]
    [InlineData("/terms")]
    [InlineData("/instalacja")]
    public async Task Post_FromAVisitorOverTheLimit_IsRefusedBeforeTheBodyIsSent(string path)
    {
        // Arrange
        using HttpClient client = _factory.CreateBrowser();
        CountedContent form = CountedContent.UrlEncodedForm(LimitOfAnOrdinaryForm + 1);

        // Act
        using HttpResponseMessage response = await client.SendAsync(PostOf(path, form));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        form.BytesSent.ShouldBe(0);
    }

    [Fact]
    public async Task Post_AtTheLimit_IsRead()
    {
        // Arrange
        using HttpClient client = _factory.CreateBrowser();
        CountedContent form = CountedContent.UrlEncodedForm(LimitOfAnOrdinaryForm);

        // Act
        using HttpResponseMessage response = await client.SendAsync(PostOf("/", form));

        // Assert: refused for its missing token, which the server can know only after it read the form.
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        form.BytesSent.ShouldBe(LimitOfAnOrdinaryForm);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AuthConstants.Roles.Translator)]
    [InlineData(AuthConstants.Roles.Reviewer)]
    public async Task Post_OfAGameExportByAnAccountThatIsNoAdmin_IsRefusedBeforeTheBodyIsSent(string? role)
    {
        // Arrange
        string ticket = role is null
            ? SignedInSession.ProtectedTicket(_factory)
            : SignedInSession.ProtectedTicketWithRole(_factory, role);
        using HttpClient client = _factory.CreateBrowser();
        (CountedContent form, string cookies) = await OpenTheImportFormAsync(client, ticket);
        int importsBefore = _factory.TranslationSystem.ImportedBytes.Count;

        // Act
        using HttpResponseMessage response = await client.SendAsync(PostOf("/import-export", form, cookies));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        form.BytesSent.ShouldBe(0);
        _factory.TranslationSystem.ImportedBytes.Count.ShouldBe(importsBefore);
    }

    [Fact]
    public async Task Post_OfAGameExportByAnAdmin_IsImportedWhole()
    {
        // Arrange
        string ticket = SignedInSession.ProtectedTicketWithRole(_factory, AuthConstants.Roles.Admin);
        using HttpClient client = _factory.CreateBrowser();
        (CountedContent form, string cookies) = await OpenTheImportFormAsync(client, ticket);

        // Act
        using HttpResponseMessage response = await client.SendAsync(PostOf("/import-export", form, cookies));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldNotBeNull().OriginalString.ShouldContain("/import-export?summary=");
        _factory.TranslationSystem.ImportedBytes.Last().ShouldBeGreaterThan(SizeOfAGameExport);
    }

    [Theory]
    [InlineData(80L * 1024 * 1024, true)]
    [InlineData(ImportUploadLimits.MaxUploadBytes, true)]
    [InlineData(ImportUploadLimits.MaxUploadBytes + 1, false)]
    public async Task Post_ByAnAdminToTheImportPage_IsWantedUpToTheUploadLimit(long size, bool wanted)
    {
        // Arrange: the form only names its size, so nothing that big is ever made.
        string ticket = SignedInSession.ProtectedTicketWithRole(_factory, AuthConstants.Roles.Admin);
        using HttpClient client = _factory.CreateBrowser();
        NamedSizeContent form = new(size);

        // Act
        try
        {
            using HttpResponseMessage _ =
                await client.SendAsync(PostOf("/import-export", form, $"{SignedInSession.CookieName}={ticket}"));
        }
        catch (HttpRequestException) when (form.WasWanted)
        {
            // The form ends the request as soon as the server wants it.
        }

        // Assert
        form.WasWanted.ShouldBe(wanted);
    }

    [Fact]
    public async Task Post_ToTheImportPageAfterTheSessionEnded_IsAnsweredBeforeTheFormIsRead()
    {
        // Arrange
        using HttpClient client = _factory.CreateBrowser();
        CountedContent form = CountedContent.UrlEncodedForm(2 * LimitOfAnOrdinaryForm);

        // Act
        using HttpResponseMessage response = await client.SendAsync(PostOf(
            "/import-export",
            form,
            $"{SignedInSession.CookieName}={SignedInSession.RunOutTicket(_factory)}"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        form.BytesSent.ShouldBe(0);
    }

    [Fact]
    public async Task Post_OfAGameExportAfterTheSessionEnded_GoesToTheSignIn()
    {
        // Arrange: sent as a browser sends it, with no question first. Then the server has to take the whole
        // body for the answer to arrive, and it takes one for 5 seconds. A small body could pass by luck.
        using HttpClient client = _factory.CreateBrowser();
        ByteArrayContent form = new(new byte[20 * 1024 * 1024]);
        form.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=form");
        HttpRequestMessage post = PostOf(
            "/import-export",
            form,
            $"{SignedInSession.CookieName}={SignedInSession.RunOutTicket(_factory)}");
        post.Headers.ExpectContinue = false;

        // Act
        using HttpResponseMessage response = await client.SendAsync(post);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldNotBeNull().OriginalString.ShouldContain("/auth/login");
    }

    [Fact]
    public async Task Post_ByAnAdminToAnotherPage_KeepsTheOrdinaryLimit()
    {
        // Arrange
        string ticket = SignedInSession.ProtectedTicketWithRole(_factory, AuthConstants.Roles.Admin);
        using HttpClient client = _factory.CreateBrowser();
        CountedContent form = CountedContent.UrlEncodedForm(LimitOfAnOrdinaryForm + 1);

        // Act
        using HttpResponseMessage response =
            await client.SendAsync(PostOf("/game-versions", form, $"{SignedInSession.CookieName}={ticket}"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        form.BytesSent.ShouldBe(0);
    }

    [Fact]
    public async Task Post_OfAWholePageOfTheLongestReasons_FitsAndIsReadWhole()
    {
        // Arrange: the biggest form of the site (#1345): 100 texts, each with a reason of 1,000 characters that the
        // form's encoding writes with nine bytes each. The list cannot load here, so the page shows what it read.
        string cookies = $"{SignedInSession.CookieName}={SignedInSession.ProtectedTicketWithRole(_factory, AuthConstants.Roles.Admin)}";
        using HttpClient client = _factory.CreateBrowser();
        using HttpRequestMessage tokenRequest = new(HttpMethod.Get, "/terms");
        tokenRequest.Headers.Add("X-Forwarded-Proto", "https");
        tokenRequest.Headers.Add("Cookie", cookies);
        using HttpResponseMessage tokenPage = await client.SendAsync(tokenRequest);
        string token = CookieJarBrowser.AntiforgeryTokenIn(await tokenPage.Content.ReadAsStringAsync()).ShouldNotBeNull();
        cookies = string.Join(
            "; ", CookieJarBrowser.SetCookiesOf(tokenPage).Select(cookie => cookie.Split(';', 2)[0]).Prepend(cookies));
        Dictionary<string, string> fields = new()
        {
            ["_handler"] = "bulk-reject",
            ["__RequestVerificationToken"] = token
        };
        for (int row = 0; row < 100; row++)
        {
            Guid text = Guid.CreateVersion7();
            fields[$"RowIds[{text}]"] = Guid.CreateVersion7().ToString();
            fields[$"RowNames[{text}]"] = $"FileId 620756992, GossipId {268_435_000 + row}";
            fields[$"Reasons[{text}]"] = new string('…', 1000);
        }

        CountedContent form = new(new FormUrlEncodedContent(fields));

        // Act
        using HttpResponseMessage response = await client.SendAsync(PostOf("/translations/send-back", form, cookies));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        form.BytesSent.ShouldBeInRange(900_000, LimitOfAnOrdinaryForm);
        string page = await response.Content.ReadAsStringAsync();
        Regex.Count(page, "<textarea id=\"reason-").ShouldBe(100);
    }

    public FormBodyLimitTests(KestrelFrontendFactory factory)
    {
        _factory = factory;
    }

    /// <summary>The form as the page draws it, with its token and cookies, and a big file.</summary>
    private static async Task<(CountedContent Form, string Cookies)> OpenTheImportFormAsync(HttpClient client, string ticket)
    {
        string sessionCookie = $"{SignedInSession.CookieName}={ticket}";
        using HttpRequestMessage request = new(HttpMethod.Get, "/import-export");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("Cookie", sessionCookie);
        using HttpResponseMessage page = await client.SendAsync(request);
        string antiforgeryToken = CookieJarBrowser.AntiforgeryTokenIn(await page.Content.ReadAsStringAsync())
            ?? throw new InvalidOperationException($"The import page answered {page.StatusCode} with no form.");
        IEnumerable<string> pageCookies = CookieJarBrowser.SetCookiesOf(page).Select(cookie => cookie.Split(';', 2)[0]);

        FileOfZeros file = new(SizeOfAGameExport);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        CountedContent form = new(new MultipartFormDataContent
        {
            { new StringContent("import-export"), "_handler" },
            { new StringContent(antiforgeryToken), "__RequestVerificationToken" },
            { new StringContent(ImportingTranslationSystem.GameVersion.Value.ToString()), "ImportInput.GameVersionId" },
            { file, "ImportInput.File", "exported.txt" }
        });

        return (form, string.Join("; ", pageCookies.Prepend(sessionCookie)));
    }

    private static HttpRequestMessage PostOf(string path, HttpContent form, string? cookies = null)
    {
        HttpRequestMessage request = new(HttpMethod.Post, path) { Content = form };
        request.Headers.ExpectContinue = true;

        // What the proxy in front of the website sends. Without it every request is redirected to HTTPS.
        request.Headers.Add("X-Forwarded-Proto", "https");
        if (cookies is not null)
        {
            request.Headers.Add("Cookie", cookies);
        }

        return request;
    }

    /// <summary>The website on its real web server, on a free port, with a stand-in translation API.</summary>
    public sealed class KestrelFrontendFactory : ProductionFrontendFactory
    {
        internal ImportingTranslationSystem TranslationSystem { get; } = new();

        public HttpClient CreateBrowser()
        {
            StartServer();
            return new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,

                // Longer than any answer takes: by default the client gives up after a second and sends the body.
                Expect100ContinueTimeout = TimeSpan.FromMinutes(1)
            })
            {
                BaseAddress = ClientOptions.BaseAddress
            };
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseUrls("http://127.0.0.1:0");
            builder.ConfigureTestServices(services => services
                .AddHttpClient(DashboardTranslationSystem.ClientName)
                .ConfigurePrimaryHttpMessageHandler(() => TranslationSystem));
        }

        public KestrelFrontendFactory()
        {
            UseKestrel();
        }
    }

    /// <summary>A form that shows whether the server wanted it, even when the send breaks off.</summary>
    internal sealed class CountedContent : HttpContent
    {
        private readonly HttpContent _content;

        /// <summary>Zero until the server wants the form, then its whole size.</summary>
        public long BytesSent { get; private set; }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            BytesSent = _content.Headers.ContentLength ?? 0;
            await _content.CopyToAsync(stream, context);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _content.Headers.ContentLength ?? 0;
            return _content.Headers.ContentLength is not null;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _content.Dispose();
            }
        }

        public static CountedContent UrlEncodedForm(int size)
        {
            ByteArrayContent content = new([.. "text="u8, .. Enumerable.Repeat((byte)'a', size - "text=".Length)]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
            return new CountedContent(content);
        }

        public CountedContent(HttpContent content)
        {
            _content = content;
            Headers.ContentType = content.Headers.ContentType;
        }
    }

    /// <summary>A big file that is written piece by piece, so no test holds it in memory.</summary>
    private sealed class FileOfZeros : HttpContent
    {
        private static readonly byte[] Piece = new byte[1024 * 1024];

        private readonly long _size;

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (long left = _size; left > 0; left -= Piece.Length)
            {
                await stream.WriteAsync(Piece.AsMemory(0, (int)Math.Min(left, Piece.Length)));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _size;
            return true;
        }

        public FileOfZeros(long size)
        {
            _size = size;
        }
    }

    /// <summary>A form of any size that costs no memory. It only notes that the server wanted it.</summary>
    private sealed class NamedSizeContent : HttpContent
    {
        private readonly long _size;

        public bool WasWanted { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            WasWanted = true;
            throw new HttpRequestException("The server wanted the form.");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _size;
            return true;
        }

        public NamedSizeContent(long size)
        {
            _size = size;
            Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        }
    }

    /// <summary>One version that takes an import. It counts the bytes of each import it gets.</summary>
    internal sealed class ImportingTranslationSystem : HttpMessageHandler
    {
        private const string TmsOrigin = "https://tms.staging.invalid";
        private const string GameVersionsHref = $"{TmsOrigin}/advertised/game-versions";
        private const string ImportHref = $"{TmsOrigin}/advertised/import";

        public static readonly GameVersionId GameVersion = GameVersionId.Create(Guid.NewGuid());

        public List<long> ImportedBytes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri ?? throw new InvalidOperationException("A call with no address.");
            switch (uri.GetLeftPart(UriPartial.Path))
            {
                case $"{TmsOrigin}/":
                    return StubAnswers.HateoasJson(new DiscoveryResponse("tms")
                    {
                        Links =
                        [
                            new LinkDto(GameVersionsHref, Rels.GameVersions, "GET"),
                            new LinkDto($"{TmsOrigin}/advertised/contributions", Rels.ContributionDataExport, "GET")
                        ]
                    });
                case GameVersionsHref:
                    return StubAnswers.HateoasJson(new CollectionResponse<GameVersionResponse>
                    {
                        Items =
                        [
                            new GameVersionResponse(GameVersion, "48.0", DateTimeOffset.UnixEpoch, GameVersionStatus.Unprocessed)
                            {
                                Links = [new LinkDto(ImportHref, Rels.Import, "POST")]
                            }
                        ],
                        Links = [new LinkDto(GameVersionsHref, Rels.Register, "POST")]
                    });
                case ImportHref:
                    ImportedBytes.Add(await CountAsync(request.Content!, cancellationToken));
                    return StubAnswers.HateoasJson(new ImportSummary(1, 0, 0, 0, 0, 0, []));
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private static async Task<long> CountAsync(HttpContent content, CancellationToken cancellationToken)
        {
            await using Stream body = await content.ReadAsStreamAsync(cancellationToken);
            byte[] piece = new byte[64 * 1024];
            long count = 0;
            int read;
            while ((read = await body.ReadAsync(piece, cancellationToken)) > 0)
            {
                count += read;
            }

            return count;
        }
    }
}

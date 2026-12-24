using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Proxy;

/// <summary>
/// The page Caddy shows while an app does not answer (#1349), on the servers' own Caddy image and
/// Caddyfile. <c>scripts/ci/classify-changes.sh</c> lists both Caddyfiles as code, so a change to one of
/// them alone still runs these tests.
/// </summary>
public sealed class UnavailablePageTests : IClassFixture<CaddyProxyFixture>
{
    private const string BrowserAccept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
    private const string ErrorLogger = "\"logger\":\"http.log.error\"";
    private const string ParityCaddyfile = ".docker/caddy/Caddyfile";
    private const string PageBlockStart = "(unavailable_page) {";
    private const string ErrorLogStart = "\tlog proxy_errors {";
    private const string PageImport = "import unavailable_page ";

    private readonly CaddyProxyFixture _proxy;

    [Theory]
    [InlineData("GET", BrowserAccept)]
    [InlineData("POST", BrowserAccept)]
    [InlineData("GET", "text/html; blazor-enhanced-nav=on")]
    [InlineData("GET", "application/xhtml+xml,text/html;q=0.9")]
    public async Task Website_WhenItsContainerIsGone_ShouldShowThePageToABrowser(string method, string accept)
    {
        using HttpRequestMessage request = BuildRequest(method, CaddyProxyFixture.WebsiteHost, "/translations", accept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string page = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        response.Content.Headers.GetValues("Content-Type").ShouldBe(["text/html; charset=utf-8"]);
        page.ShouldContain("<title>Zaraz wracamy — lotro-translator.pl</title>");
        page.ShouldContain("<h1>Zaraz wracamy</h1>");
        page.ShouldContain("<p>Strona chwilowo nie odpowiada");
        page.ShouldContain("czy wysłać dane ponownie. Zgódź się");
    }

    [Fact]
    public async Task Website_WhenItsContainerRunsButDoesNotListenYet_ShouldShowThePageToABrowser()
    {
        await using IAsyncDisposable app = await _proxy.StartAppAsync(
            CaddyProxyFixture.WebsiteContainer, CaddyProxyFixture.AppPort + 1, HttpStatusCode.OK, "not the app's port");
        string path = $"/{Guid.NewGuid()}";
        using HttpRequestMessage request = BuildRequest("GET", CaddyProxyFixture.WebsiteHost, path, BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string page = await response.Content.ReadAsStringAsync();
        IReadOnlyList<string> log = await _proxy.ReadLogUntilAsync(path);
        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        page.ShouldContain("<h1>Zaraz wracamy</h1>");
        log.Single(line => line.Contains(path, StringComparison.Ordinal))
            .ShouldContain("connection refused", Case.Sensitive, "the container was gone, so the call never reached a closed port");
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Page_WhenCaddyFailsTheCallWithAnotherGatewayStatus_ShouldBeShownWithThatStatus(HttpStatusCode status)
    {
        using HttpRequestMessage request = BuildRequest("GET", CaddyProxyFixture.FailingHost, $"/{(int)status}", BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string page = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status);
        page.ShouldContain("<h1>Zaraz wracamy</h1>");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Page_WhenCaddyFailsTheCallForAnotherReason_ShouldNotBeShown(HttpStatusCode status)
    {
        using HttpRequestMessage request = BuildRequest("GET", CaddyProxyFixture.FailingHost, $"/{(int)status}", BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status);
        body.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task SignInServer_WhenItsContainerIsGone_ShouldShowItsOwnPageWithALinkToTheWebsite(string method)
    {
        using HttpRequestMessage request = BuildRequest(method, CaddyProxyFixture.SignInHost, "/Account/Login", BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string page = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        page.ShouldContain("<title>Logowanie chwilowo niedostępne — lotro-translator.pl</title>");
        page.ShouldContain("<h1>Logowanie chwilowo niedostępne</h1>");
        page.ShouldContain("<p>Usługa logowania chwilowo nie odpowiada");
        page.ShouldContain($"<a href=\"https://{CaddyProxyFixture.WebsiteHost}/\">Wróć na stronę główną</a>");
    }

    [Theory]
    [InlineData(CaddyProxyFixture.WebsiteHost)]
    [InlineData(CaddyProxyFixture.SignInHost)]
    public async Task Page_ShouldLoadNothingAndNeverBeStored(string host)
    {
        using HttpRequestMessage request = BuildRequest("GET", host, "/", BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        response.Headers.GetValues("Content-Security-Policy").ShouldBe(
            ["default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'"]);
        response.Headers.GetValues("Cache-Control").ShouldBe(["no-store"]);
        response.Headers.GetValues("Referrer-Policy").ShouldBe(["no-referrer"]);
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
    }

    [Fact]
    public async Task WebsitePage_ShouldOfferNoRefreshOfItsOwn()
    {
        using HttpRequestMessage request = BuildRequest("POST", CaddyProxyFixture.WebsiteHost, "/translations/1", BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string page = await response.Content.ReadAsStringAsync();
        response.Headers.Contains("Refresh").ShouldBeFalse();
        page.ShouldNotContain("http-equiv");
        page.ShouldNotContain("<a ");
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task Page_ShouldHoldNothingFromTheRequest(string method)
    {
        using HttpRequestMessage request = BuildRequest(
            method, CaddyProxyFixture.SignInHost, "/Account/marker-path?token=marker-query", BrowserAccept);
        request.Headers.Referrer = new Uri("https://marker-referrer.example/");

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string page = await response.Content.ReadAsStringAsync();
        page.ShouldNotContain("marker");
    }

    [Theory]
    [InlineData(CaddyProxyFixture.WebsiteHost, "application/json")]
    [InlineData(CaddyProxyFixture.WebsiteHost, "*/*")]
    [InlineData(CaddyProxyFixture.WebsiteHost, null)]
    [InlineData(CaddyProxyFixture.SignInHost, "application/json")]
    [InlineData(CaddyProxyFixture.TranslationApiHost, BrowserAccept)]
    public async Task OtherClientsAndTheTranslationApi_WhenTheAppIsGone_ShouldKeepTheEmptyAnswer(string host, string? accept)
    {
        using HttpRequestMessage request = BuildRequest("GET", host, "/", accept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        body.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Website_WhenItAnswersWithItsOwnError_ShouldKeepItsOwnPage(HttpStatusCode status)
    {
        await using IAsyncDisposable app = await _proxy.StartAppAsync(
            CaddyProxyFixture.WebsiteContainer, CaddyProxyFixture.AppPort, status, "the app's own page");
        using HttpRequestMessage request = BuildRequest("GET", CaddyProxyFixture.WebsiteHost, "/", BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status);
        body.ShouldBe("the app's own page");
    }

    /// <summary>
    /// The second call comes after the first, so once its line is there, every line of the first is too.
    /// </summary>
    [Theory]
    [InlineData(CaddyProxyFixture.WebsiteHost)]
    [InlineData(CaddyProxyFixture.TranslationApiHost)]
    public async Task FailedCall_ShouldLeaveExactlyOneLineInTheLog(string host)
    {
        string path = $"/{Guid.NewGuid()}";
        string laterPath = $"/{Guid.NewGuid()}";
        using HttpRequestMessage request = BuildRequest("GET", host, path, BrowserAccept);
        using HttpRequestMessage laterRequest = BuildRequest("GET", host, laterPath, BrowserAccept);

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);
        using HttpResponseMessage laterResponse = await _proxy.Client.SendAsync(laterRequest);

        IReadOnlyList<string> log = await _proxy.ReadLogUntilAsync(laterPath);
        log.Count(line => line.Contains(path, StringComparison.Ordinal)).ShouldBe(1);
        log.Single(line => line.Contains(path, StringComparison.Ordinal)).ShouldContain(ErrorLogger);
    }

    [Fact]
    public async Task FailedCall_ShouldLeaveItsPathInTheLogWithoutTheQueryAndTheHeaders()
    {
        string path = $"/{Guid.NewGuid()}";
        using HttpRequestMessage request = BuildRequest(
            "GET", CaddyProxyFixture.SignInHost, $"{path}?email=marker-email&code=marker-code", BrowserAccept);
        request.Headers.Add("X-Marker", "marker-header");

        using HttpResponseMessage response = await _proxy.Client.SendAsync(request);

        IReadOnlyList<string> log = await _proxy.ReadLogUntilAsync(path);
        string line = log.Single(line => line.Contains(path, StringComparison.Ordinal));
        line.ShouldContain($"\"host\":\"{CaddyProxyFixture.SignInHost}\"");
        line.ShouldContain($"\"uri\":\"{path}\"");
        line.ShouldNotContain("marker");
    }

    /// <summary>
    /// A <c>log</c> block with no name would replace Caddy's default log and drop these lines.
    /// </summary>
    [Fact]
    public async Task CertificateLines_ShouldStillReachTheLog()
    {
        IReadOnlyList<string> log = await _proxy.ReadLogUntilAsync("certificate obtained successfully");

        log.ShouldContain(line => line.Contains("\"logger\":\"tls.obtain\"", StringComparison.Ordinal));
    }

    [Fact]
    public void ParityStack_ShouldHaveTheSamePageAsTheServers()
    {
        string server = CaddyProxyFixture.ReadRepositoryFile(CaddyProxyFixture.ServerCaddyfile);
        string parity = CaddyProxyFixture.ReadRepositoryFile(ParityCaddyfile);

        IReadOnlyList<string> serverPage = ReadPageLines(server.Replace("{$DOMAIN_APP}", "app.lotro.test", StringComparison.Ordinal));
        IReadOnlyList<string> parityPage = ReadPageLines(parity);

        serverPage.Count(line => line.StartsWith(PageImport, StringComparison.Ordinal)).ShouldBe(2);
        parityPage.ShouldBe(serverPage);
    }

    /// <summary>
    /// No test starts Caddy with the parity stack's file, so this compares its copy of the second log.
    /// </summary>
    [Fact]
    public void ParityStack_ShouldHaveTheSameErrorLogAsTheServers()
    {
        string server = CaddyProxyFixture.ReadRepositoryFile(CaddyProxyFixture.ServerCaddyfile);
        string parity = CaddyProxyFixture.ReadRepositoryFile(ParityCaddyfile);

        int start = server.IndexOf(ErrorLogStart, StringComparison.Ordinal);
        int end = server.IndexOf("\n\t}", start, StringComparison.Ordinal) + "\n\t}".Length;

        parity.ShouldContain(server[start..end], Case.Sensitive);
    }

    public UnavailablePageTests(CaddyProxyFixture proxy)
    {
        _proxy = proxy;
    }

    private static HttpRequestMessage BuildRequest(string method, string host, string pathAndQuery, string? accept)
    {
        HttpRequestMessage request = new(HttpMethod.Parse(method), new Uri($"https://{host}{pathAndQuery}"));
        if (accept is not null)
        {
            request.Headers.Accept.ParseAdd(accept);
        }

        if (request.Method == HttpMethod.Post)
        {
            request.Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("text", "marker-text")]);
        }

        return request;
    }

    /// <summary>
    /// The block of the page, then each import with the line after it, which names the app of that site.
    /// </summary>
    private static List<string> ReadPageLines(string caddyfile)
    {
        string[] lines = caddyfile.Split('\n');
        int start = Array.IndexOf(lines, PageBlockStart);
        int end = Array.IndexOf(lines, "}", start);

        return
        [
            .. lines[start..(end + 1)],
            .. lines.Zip(lines.Skip(1), (line, next) => $"{line.Trim()} | {next.Trim()}")
                .Where(pair => pair.StartsWith(PageImport, StringComparison.Ordinal))
        ];
    }
}

using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

/// <summary>
/// The Caddy image the servers run, with the real <c>.docker/hetzner/Caddyfile</c>, on a network with no
/// app on it. A test that needs an app starts a stand-in under the app's name. One site is added for the
/// tests: <see cref="FailingHost"/>.
/// </summary>
public sealed partial class CaddyProxyFixture : IAsyncLifetime
{
    public const string ServerCaddyfile = ".docker/hetzner/Caddyfile";
    public const string WebsiteHost = "app.localhost";
    public const string SignInHost = "auth.localhost";
    public const string TranslationApiHost = "tms.localhost";
    public const string FailingHost = "failing.localhost";
    public const string WebsiteContainer = "frontend";
    public const int AppPort = 8080;

    private const int HttpsPort = 443;
    private const string ComposeFile = "compose.hetzner.yaml";
    private const string SolutionFile = "LotroKoniecDev.slnx";

    /// <summary>
    /// One more site, only for the tests: it imports the servers' page and fails every call with the
    /// status its path names. Caddy itself answers 504 only minutes after an app went silent.
    /// </summary>
    private const string FailingSite =
        $$"""

          {{FailingHost}} {
              import unavailable_page "Zaraz wracamy" "Strona" ""
              error "a failure the test asked for" {path.0}
          }

          """;

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Every variable of the Caddyfile. An empty site name breaks the whole file, so a new variable must
    /// join this list. Caddy gives a <c>*.localhost</c> name its own certificate and calls no outside
    /// authority for it. The hash is the unusable default from the compose file.
    /// </summary>
    private static readonly Dictionary<string, string> CaddyfileVariables = new()
    {
        ["ACME_EMAIL"] = "caddy@example.com",
        ["XROBOTS"] = "all",
        ["DOMAIN_APP"] = WebsiteHost,
        ["DOMAIN_APP_WWW"] = "www-app.localhost",
        ["DOMAIN_AUTH"] = SignInHost,
        ["DOMAIN_TMS"] = TranslationApiHost,
        ["TKS_DOMAIN_APP"] = "tks-app.localhost",
        ["TKS_DOMAIN_APP_WWW"] = "tks-www.localhost",
        ["TKS_DOMAIN_API"] = "tks-api.localhost",
        ["DOMAIN_OBS"] = "obs.localhost",
        ["OBS_ALLOWED_PUSH_IP"] = "127.0.0.1/32",
        ["OBS_PUSH_USER"] = "nobody",
        ["OBS_PUSH_PASSWORD_HASH"] = "$2a$14$4RPQokPEOhwXYs1Tbek6EuBbKEMGFJ2uCzRPSN.8xs2Cwctnu7kda"
    };

    private readonly INetwork _network;
    private readonly IContainer _caddy;
    private HttpClient? _client;

    public HttpClient Client => _client ?? throw new InvalidOperationException("Fixture not initialized.");

    public async Task InitializeAsync()
    {
        await _network.CreateAsync();
        await _caddy.StartAsync();
        _client = CreateClient(await ReadRootCertificateAsync());

        foreach (string host in new[] { WebsiteHost, SignInHost, TranslationApiHost, FailingHost })
        {
            await WaitUntilAnsweredAsync(host);
        }
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        await _caddy.DisposeAsync();
        await _network.DisposeAsync();
    }

    /// <summary>
    /// Starts a stand-in for an app: a server that gives every request the same answer. It is Caddy's own
    /// <c>respond</c> command, so the suite pulls no other image.
    /// </summary>
    public async Task<IAsyncDisposable> StartAppAsync(string name, int port, HttpStatusCode status, string body)
    {
        IContainer app = new ContainerBuilder(ReadServerImage())
            .WithNetwork(_network)
            .WithNetworkAliases(name)
            .WithCommand("caddy", "respond", "--listen", $":{port}", "--status", $"{(int)status}", "--body", body)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(port))
            .Build();
        await app.StartAsync();

        return app;
    }

    /// <summary>
    /// Caddy's log so far. It comes from Docker a moment after Caddy wrote it, so this waits for a line
    /// with <paramref name="awaitedText"/>.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadLogUntilAsync(string awaitedText)
    {
        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            (string stdout, string stderr) = await _caddy.GetLogsAsync();
            string log = stdout + stderr;
            if (log.Contains(awaitedText, StringComparison.Ordinal))
            {
                return log.Split('\n');
            }

            if (elapsed.Elapsed >= WaitLimit)
            {
                throw new TimeoutException($"Caddy logged no line with '{awaitedText}'. Its log:\n{log}");
            }

            await Task.Delay(RetryPause);
        }
    }

    public static string ReadRepositoryFile(string path)
    {
        return File.ReadAllText(RepositoryPath(path));
    }

    public CaddyProxyFixture()
    {
        _network = new NetworkBuilder().Build();
        _caddy = new ContainerBuilder(ReadServerImage())
            .WithNetwork(_network)
            .WithPortBinding(HttpsPort, true)
            .WithEnvironment(CaddyfileVariables)
            .WithResourceMapping(
                Encoding.UTF8.GetBytes(ReadRepositoryFile(ServerCaddyfile) + FailingSite),
                FilePath.Of("/etc/caddy/Caddyfile"))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(HttpsPort))
            .Build();
    }

    /// <summary>
    /// The names resolve to Caddy here and nowhere else, so every connection goes to the container.
    /// </summary>
    private HttpClient CreateClient(X509Certificate2 rootCertificate)
    {
        X509ChainPolicy chainPolicy = new()
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck
        };
        chainPolicy.CustomTrustStore.Add(rootCertificate);

        SocketsHttpHandler handler = new()
        {
            SslOptions = { CertificateChainPolicy = chainPolicy },
            ConnectCallback = async (_, cancellationToken) => await ConnectToCaddyAsync(cancellationToken)
        };

        return new HttpClient(handler);
    }

    private async Task<Stream> ConnectToCaddyAsync(CancellationToken cancellationToken)
    {
        TcpClient connection = new();
        try
        {
            await connection.ConnectAsync(_caddy.Hostname, _caddy.GetMappedPublicPort(HttpsPort), cancellationToken);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        return connection.GetStream();
    }

    private async Task<X509Certificate2> ReadRootCertificateAsync()
    {
        byte[] pem = await _caddy.ReadFileAsync("/data/caddy/pki/authorities/local/root.crt");

        return X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(pem));
    }

    /// <summary>
    /// Caddy opens its port before every site has a certificate, and a connection made too early fails.
    /// </summary>
    private async Task WaitUntilAnsweredAsync(string host)
    {
        Stopwatch elapsed = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                using HttpResponseMessage response = await Client.GetAsync(new Uri($"https://{host}/"));
                return;
            }
            catch (HttpRequestException) when (elapsed.Elapsed < WaitLimit)
            {
                await Task.Delay(RetryPause);
            }
        }
    }

    /// <summary>
    /// The one Caddy pin of the servers, so a Dependabot bump runs these tests on the new image.
    /// </summary>
    private static string ReadServerImage()
    {
        MatchCollection matches = CaddyImageLine().Matches(ReadRepositoryFile(ComposeFile));

        return matches.Count == 1
            ? matches[0].Groups["reference"].Value
            : throw new InvalidOperationException(
                $"{ComposeFile} must have exactly one 'image: caddy:…' line, but it has {matches.Count}.");
    }

    private static string RepositoryPath(string path)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
            {
                return Path.Combine([directory.FullName, .. path.Split('/')]);
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find the solution directory ({SolutionFile}) above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"^[ \t]*image:[ \t]*(?<reference>caddy:\S+)[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex CaddyImageLine();
}

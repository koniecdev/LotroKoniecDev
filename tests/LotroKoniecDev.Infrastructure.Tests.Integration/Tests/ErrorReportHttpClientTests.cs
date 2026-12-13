using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>The registered client of the error reports, against a server on this computer that behaves badly (ADR-0081).</summary>
public sealed class ErrorReportHttpClientTests : IDisposable
{
    private readonly HttpListener _server = new();
    private readonly Uri _address;

    public void Dispose() => _server.Close();

    [Fact]
    public async Task PostAsync_AServerThatRedirectsAndSetsACookie_IsNotFollowedAndGetsNoCookieBack()
    {
        // Arrange
        await using ServiceProvider services = new ServiceCollection().AddInfrastructureServices().BuildServiceProvider();
        HttpClient client = services.GetRequiredKeyedService<HttpClient>(InfrastructureDependencyInjection.ErrorReportHttpClientKey);
        Task<List<(string Path, string? Cookie)>> served = AnswerTwiceAsync();

        // Act
        using StringContent report = new("a report");
        using HttpResponseMessage first = await client.PostAsync(_address, report);
        using StringContent secondReport = new("another report");
        using HttpResponseMessage second = await client.PostAsync(_address, secondReport);

        // Assert: a followed redirect would ask for the other path, and a cookie would tie the two reports together.
        first.StatusCode.ShouldBe(HttpStatusCode.Found);
        second.StatusCode.ShouldBe(HttpStatusCode.Found);
        (await served).ShouldBe([("/envelope/", null), ("/envelope/", null)]);
    }

    [Fact]
    public void Timeout_TheRegisteredClient_EndsASilentSendAfterHalfAMinute()
    {
        // Arrange: after a crash the player cannot close the report window while a send is on its way.
        using ServiceProvider services = new ServiceCollection().AddInfrastructureServices().BuildServiceProvider();

        // Act
        HttpClient client = services.GetRequiredKeyedService<HttpClient>(InfrastructureDependencyInjection.ErrorReportHttpClientKey);

        // Assert
        client.Timeout.ShouldBe(TimeSpan.FromSeconds(30));
    }

    public ErrorReportHttpClientTests()
    {
        _address = new Uri($"http://127.0.0.1:{FreePort()}/envelope/");
        _server.Prefixes.Add($"http://127.0.0.1:{_address.Port}/");
        _server.Start();
    }

    private async Task<List<(string Path, string? Cookie)>> AnswerTwiceAsync()
    {
        List<(string Path, string? Cookie)> requests = [];
        while (requests.Count < 2)
        {
            HttpListenerContext context = await _server.GetContextAsync();
            requests.Add((context.Request.Url!.AbsolutePath, context.Request.Headers["Cookie"]));
            context.Response.StatusCode = (int)HttpStatusCode.Found;
            context.Response.Headers["Location"] = "/somewhere-else/";
            context.Response.Headers["Set-Cookie"] = "id=1; Path=/";
            context.Response.Close();
        }

        return requests;
    }

    private static int FreePort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}

using System.Text;
using LotroKoniecDev.Tests.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.ErrorPages;

/// <summary>
/// The largest body a page, the token endpoint and a JSON endpoint read. The in-memory test server holds no
/// such limit, so this host listens on a real port.
/// </summary>
[Collection("AuthApi")]
public sealed class RequestBodyLimitTests : IAsyncLifetime
{
    private const int Limit = 1024 * 1024;
    private const string Form = "application/x-www-form-urlencoded";
    private const string Json = "application/json";

    private readonly WebApplicationFactory<Program> _host;

    public Task InitializeAsync()
    {
        _host.UseKestrel();
        _host.StartServer();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData("Account/Login", Form, "text=")]
    [InlineData("connect/token", Form, "grant_type=")]
    [InlineData("auth/forgot-password", Json, "{ }")]
    public async Task Post_AtTheLimit_IsRead(string path, string mediaType, string start)
    {
        // Act
        (HttpStatusCode status, bool wasWanted) = await PostAsync(path, mediaType, start, Limit);

        // Assert: no body here is a good one, so one that was read gets a 400.
        wasWanted.ShouldBeTrue();
        status.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("Account/Login", Form, "text=")]
    [InlineData("connect/token", Form, "grant_type=")]
    [InlineData("auth/forgot-password", Json, "{ }")]
    public async Task Post_OverTheLimit_IsRefusedUnread(string path, string mediaType, string start)
    {
        // Act
        (HttpStatusCode status, bool wasWanted) = await PostAsync(path, mediaType, start, Limit + 1);

        // Assert
        wasWanted.ShouldBeFalse();
        status.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
    }

    public RequestBodyLimitTests(AuthSystemApiFactory factory)
    {
        // A second outbox relay on this database could take a row that another test waits for.
        _host = factory.GetHostWithoutOutboxRelay()
            .WithWebHostBuilder(builder => builder.UseUrls("http://127.0.0.1:0"));
    }

    private async Task<(HttpStatusCode Status, bool WasWanted)> PostAsync(string path, string mediaType, string start, int size)
    {
        using HttpClient client = AskedContent.CreateClient(_host.ClientOptions.BaseAddress);
        AskedContent content = new(Encoding.UTF8.GetBytes(start.PadRight(size)), mediaType);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Content = content;
        request.Headers.ExpectContinue = true;

        using HttpResponseMessage response = await client.SendAsync(request);
        return (response.StatusCode, content.WasWanted);
    }
}

using System.Net.Http.Headers;
using System.Text;
using LotroKoniecDev.SharedKernel.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.ErrorContract;

/// <summary>
/// The largest body each kind of endpoint reads. The in-memory test server holds no such limit, so this
/// host listens on a real port.
/// </summary>
[Collection("TranslationApi")]
public sealed class RequestBodyLimitTests : IAsyncLifetime
{
    private const int Limit = 1024 * 1024;

    private readonly WebApplicationFactory<Program> _host;

    public Task InitializeAsync()
    {
        _host.UseKestrel();
        _host.StartServer();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Theory]
    [InlineData(Limit, HttpStatusCode.NotFound)]
    [InlineData(Limit + 1, HttpStatusCode.RequestEntityTooLarge)]
    public async Task Put_OfATranslatedText_IsReadUpToTheLimit(int size, HttpStatusCode expected)
    {
        // Arrange: white space after the JSON, so only the size differs. No such row, so a body that was read
        // gets a 404.
        using HttpClient client = CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Put, $"/api/v1/translations/{Guid.NewGuid()}/translated-text");
        request.Content = new StringContent("""{ "translatedText": "Topór" }""".PadRight(size - 1), Encoding.UTF8, "application/json");
        request.Content.Headers.ContentLength.ShouldBe(size);
        request.Headers.ExpectContinue = true;

        // Act
        using HttpResponseMessage response = await client.SendAsync(request);

        // Assert
        response.StatusCode.ShouldBe(expected);
    }

    [Fact]
    public async Task Post_OfAnExportOverTheLimit_IsStillRead()
    {
        // Arrange
        using HttpClient client = CreateClient();
        ByteArrayContent file = new(new byte[2 * Limit]);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using MultipartFormDataContent form = new() { { file, "file", "exported.txt" } };

        // Act: no such version, so the answer comes after the body was read.
        using HttpResponseMessage response = await client.PostAsync($"/api/v1/game-versions/{Guid.NewGuid()}/import", form);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    public RequestBodyLimitTests(TranslationSystemApiFactory factory)
    {
        _host = factory.WithWebHostBuilder(builder => builder.UseUrls("http://127.0.0.1:0"));
    }

    /// <summary>
    /// Waits for the server's go-ahead before it sends a body that asks first. The server refuses a long one
    /// from its length alone and closes the connection, and a client that already sends gets a broken pipe
    /// instead of the answer.
    /// </summary>
    private HttpClient CreateClient()
    {
        HttpClient client = new(new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromMinutes(1) })
        {
            BaseAddress = _host.ClientOptions.BaseAddress
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin, subject: Guid.NewGuid()));

        return client;
    }
}

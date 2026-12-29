using System.Net.Http.Headers;
using System.Text;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.Tests.Shared;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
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
    [InlineData(Limit, true, HttpStatusCode.NotFound, "TranslationEntity.NotFound")]
    [InlineData(Limit + 1, false, HttpStatusCode.RequestEntityTooLarge, "Http.PayloadTooLarge")]
    public async Task Put_OfATranslatedText_IsReadUpToTheLimit(int size, bool isRead, HttpStatusCode expected, string expectedCode)
    {
        // Arrange: white space after the JSON, so only the size differs. No such row, so a body that was read
        // gets a 404.
        using HttpClient client = CreateClient();
        AskedContent body = new(Encoding.UTF8.GetBytes("""{ "translatedText": "Miecz" }""".PadRight(size)), "application/json");
        using HttpRequestMessage request = new(HttpMethod.Put, $"/api/v1/translations/{Guid.NewGuid()}/translated-text");
        request.Content = body;
        request.Headers.ExpectContinue = true;

        // Act
        using HttpResponseMessage response = await client.SendAsync(request);

        // Assert
        body.WasWanted.ShouldBe(isRead);
        response.StatusCode.ShouldBe(expected);
        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem.ShouldNotBeNull().Extensions["errorCode"].ShouldNotBeNull().ToString().ShouldBe(expectedCode);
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

    [Fact]
    public async Task Post_OfACatalogZipOverTheLimit_IsStillRead()
    {
        // Arrange
        using HttpClient client = CreateClient();
        using MultipartFormDataContent form = new()
        {
            { new ByteArrayContent(new byte[2 * Limit]), "file", "companion.zip" },
            { new StringContent("Update 50.4"), "datasetLabel" }
        };

        // Act: these bytes are no zip, so the answer comes after the body was read.
        using HttpResponseMessage response = await client.PostAsync("/api/v1/catalog-entries/import", form);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem.ShouldNotBeNull().Extensions["errorCode"].ShouldNotBeNull().ToString().ShouldBe("CatalogImport.NotAZip");
    }

    public RequestBodyLimitTests(TranslationSystemApiFactory factory)
    {
        _host = factory.WithWebHostBuilder(builder => builder.UseUrls("http://127.0.0.1:0"));
    }

    private HttpClient CreateClient()
    {
        HttpClient client = AskedContent.CreateClient(_host.ClientOptions.BaseAddress);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin, subject: Guid.NewGuid()));

        return client;
    }
}

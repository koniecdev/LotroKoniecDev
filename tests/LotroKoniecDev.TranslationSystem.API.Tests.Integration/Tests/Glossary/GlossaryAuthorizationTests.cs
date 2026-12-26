using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

/// <summary>
/// Who may do what with the glossary (owner decisions of 2026-11-13, #1369): every translator reads it,
/// reviewers and the admin change it, and only the admin loads the first terms.
/// </summary>
[Collection("TranslationApi")]
public sealed class GlossaryAuthorizationTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;

    public Task InitializeAsync() => _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("GET", GlossaryCalls.Route)]
    [InlineData("GET", GlossaryCalls.ChangesRoute)]
    [InlineData("POST", GlossaryCalls.Route)]
    [InlineData("PUT", "/api/v1/glossary/3f0c1f8e-6c0a-4f0e-9f61-1f3e3b6f7a10")]
    [InlineData("DELETE", "/api/v1/glossary/3f0c1f8e-6c0a-4f0e-9f61-1f3e3b6f7a10")]
    [InlineData("POST", GlossaryCalls.ImportRoute)]
    public async Task AnyCall_WithoutAToken_ShouldReturn401(string method, string route)
    {
        // Act
        HttpResponseMessage response = await SendAsync(_factory.CreateClient(), method, route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("POST", GlossaryCalls.Route)]
    [InlineData("PUT", "/api/v1/glossary/3f0c1f8e-6c0a-4f0e-9f61-1f3e3b6f7a10")]
    [InlineData("DELETE", "/api/v1/glossary/3f0c1f8e-6c0a-4f0e-9f61-1f3e3b6f7a10")]
    [InlineData("POST", GlossaryCalls.ImportRoute)]
    public async Task AWrite_AsAPlainTranslator_ShouldReturn403(string method, string route)
    {
        // Act
        HttpResponseMessage response = await SendAsync(_factory.TranslatorClient(), method, route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Import_AsAReviewer_ShouldReturn403()
    {
        // Act
        HttpResponseMessage response = await SendAsync(_factory.ReviewerClient(), "POST", GlossaryCalls.ImportRoute);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer)]
    [InlineData(AuthConstants.Roles.Admin)]
    public async Task EveryWriteOfAnEntry_AsAReviewerOrTheAdmin_ShouldPass(params string[] roles)
    {
        // Arrange
        using HttpClient client = _factory.ClientAs(roles);

        // Act
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf");
        HttpResponseMessage update = await client.PutAsJsonAsync(
            GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Szeryf Shire"));
        HttpResponseMessage removal = await client.DeleteAsync(GlossaryCalls.RouteOf(entry.Id));

        // Assert
        update.StatusCode.ShouldBe(HttpStatusCode.OK);
        removal.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    public GlossaryAuthorizationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string route)
    {
        HttpRequestMessage request = new(new HttpMethod(method), route);
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { });
        }

        return client.SendAsync(request);
    }
}

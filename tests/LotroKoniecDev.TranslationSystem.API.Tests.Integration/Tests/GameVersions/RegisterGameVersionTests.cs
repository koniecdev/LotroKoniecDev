using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.GameVersions;

[Collection("TranslationApi")]
public sealed class RegisterGameVersionTests : IAsyncLifetime
{
    private const string Route = "/api/v1/game-versions";
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;

    public RegisterGameVersionTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\" CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Register_WithNewVersion_ShouldReturn201UnprocessedAndAppearInList()
    {
        // Arrange: stored canonical ("48").
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("48.0"));
        GameVersionResponse? body = await response.Content.ReadFromJsonAsync<GameVersionResponse>(JsonOptions);
        CollectionResponse<GameVersionResponse>? list = await (await client.GetAsync(Route))
            .Content.ReadFromJsonAsync<CollectionResponse<GameVersionResponse>>(JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        body.ShouldNotBeNull();
        response.Headers.Location!.ToString().ShouldContain($"/api/v1/game-versions/{body.Id.Value}");
        body.Version.ShouldBe("48");
        body.Status.ShouldBe(GameVersionStatus.Unprocessed);
        list.ShouldNotBeNull();
        list.Items.ShouldContain(version => version.Version == "48");
    }

    [Fact]
    public async Task Register_DuplicateAcrossEquivalentNotations_ShouldReturn422()
    {
        // Arrange: "48" and "48.0.0" are the same version.
        using HttpClient client = AdminClient();
        await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("48"));

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("48.0.0"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        CollectionResponse<GameVersionResponse>? list = await (await client.GetAsync(Route))
            .Content.ReadFromJsonAsync<CollectionResponse<GameVersionResponse>>(JsonOptions);
        list.ShouldNotBeNull();
        list.Items.Count(version => version.Version == "48").ShouldBe(1);
    }

    [Fact]
    public async Task Register_WithALowerNumberThanARegisteredOne_ShouldReturn422AndStoreNothing()
    {
        // Arrange: the literal errorCode is the wire contract the Frontend's Polish text is keyed on, so
        // a rename must fail here.
        using HttpClient client = AdminClient();
        (await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("50"))).StatusCode.ShouldBe(HttpStatusCode.Created);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("49.2"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("GameVersionEntity.NotHigherThanEarlierVersions");
        (await ListVersionStringsAsync(client)).ShouldBe(["50"]);
    }

    [Fact]
    public async Task Register_ADeletedVersionAgainUnderANewerOne_ShouldReturn422()
    {
        // Arrange: with a new date, the old version would take an old export and supersede newer ones.
        using HttpClient client = AdminClient();
        HttpResponseMessage older = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("48"));
        await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("50"));
        (await client.DeleteAsync(older.Headers.Location)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("48"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ListVersionStringsAsync(client)).ShouldBe(["50"]);
    }

    [Fact]
    public async Task Register_WithInvalidFormat_ShouldReturn400()
    {
        // Arrange
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("banana"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Register_WithEmptyVersion_ShouldReturn400()
    {
        // Arrange
        using HttpClient client = AdminClient();

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("   "));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Register_AsTranslator_ShouldReturn403()
    {
        // Arrange
        using HttpClient client = TranslatorClient();

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(Route, new RegisterGameVersionRequest("48.0"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Register_WithoutToken_ShouldReturn401()
    {
        // Act
        HttpResponseMessage response = await _factory.CreateClient().PostAsJsonAsync(Route, new RegisterGameVersionRequest("48.0"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync();
        using JsonDocument document = await JsonDocument.ParseAsync(stream);
        return document.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private static async Task<string[]> ListVersionStringsAsync(HttpClient client)
    {
        CollectionResponse<GameVersionResponse>? list = await (await client.GetAsync(Route))
            .Content.ReadFromJsonAsync<CollectionResponse<GameVersionResponse>>(JsonOptions);
        list.ShouldNotBeNull();
        return list.Items.Select(version => version.Version).ToArray();
    }

    private HttpClient AdminClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin));
        return client;
    }

    private HttpClient TranslatorClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator));
        return client;
    }
}

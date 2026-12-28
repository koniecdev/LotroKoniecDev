using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.GameVersions;

[Collection("TranslationApi")]
public sealed class ListGameVersionsTests : IAsyncLifetime
{
    private const string Route = "/api/v1/game-versions";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;

    public ListGameVersionsTests(TranslationSystemApiFactory factory)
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
    public async Task List_ReturnsVersionsNewestFirstWithStatus()
    {
        // Arrange: three versions detected on different days, with mixed lifecycle statuses.
        await SeedAsync("47.0", Now, GameVersionStatus.Superseded);
        await SeedAsync("47.1", Now.AddDays(1), GameVersionStatus.Processed);
        await SeedAsync("48.0", Now.AddDays(2), GameVersionStatus.Unprocessed);
        using HttpClient client = TranslatorClient();

        // Act
        CollectionResponse<GameVersionResponse>? body = await (await client.GetAsync(Route))
            .Content.ReadFromJsonAsync<CollectionResponse<GameVersionResponse>>(JsonOptions);

        // Assert: newest first, stored canonical.
        body.ShouldNotBeNull();
        GameVersionResponse[] items = body.Items.ToArray();
        items.Length.ShouldBe(3);
        items[0].Version.ShouldBe("48");
        items[0].Status.ShouldBe(GameVersionStatus.Unprocessed);
        items[1].Version.ShouldBe("47.1");
        items[1].Status.ShouldBe(GameVersionStatus.Processed);
        items[2].Version.ShouldBe("47");
        items[2].Status.ShouldBe(GameVersionStatus.Superseded);
    }

    [Fact]
    public async Task List_WhenTheDatesDisagreeWithTheNumbers_OrdersByNumber()
    {
        // Arrange: the highest number has the oldest date, and 48.10 sorts below 48.9 as text.
        await SeedAsync("100", Now, GameVersionStatus.Unprocessed);
        await SeedAsync("48.10", Now.AddDays(1), GameVersionStatus.Processed);
        await SeedAsync("48.9", Now.AddDays(2), GameVersionStatus.Processed);
        await SeedAsync("49", Now.AddDays(3), GameVersionStatus.Processed);

        // Act
        GameVersionResponse[] items = await ListVersionsAsync("");

        // Assert
        items.Select(item => item.Version).ShouldBe(["100", "49", "48.10", "48.9"]);
    }

    [Theory]
    [InlineData("?sort=")]
    [InlineData("?sort=%20%20")]
    public async Task List_WithABlankSort_OrdersByNumberLikeNoSort(string queryString)
    {
        // Arrange: the highest number has the oldest date.
        await SeedAsync("100", Now, GameVersionStatus.Unprocessed);
        await SeedAsync("48.9", Now.AddDays(1), GameVersionStatus.Processed);
        await SeedAsync("48.10", Now.AddDays(2), GameVersionStatus.Processed);

        // Act
        GameVersionResponse[] items = await ListVersionsAsync(queryString);

        // Assert
        items.Select(item => item.Version).ShouldBe(["100", "48.10", "48.9"]);
    }

    [Fact]
    public async Task List_WithSortVersionAscending_OrdersLexicographically()
    {
        // Arrange: stored canonical and sorted as strings.
        await SeedAsync("47.0", Now, GameVersionStatus.Unprocessed);
        await SeedAsync("48.0", Now.AddDays(1), GameVersionStatus.Unprocessed);
        await SeedAsync("46.5", Now.AddDays(2), GameVersionStatus.Unprocessed);

        // Act
        GameVersionResponse[] items = await ListVersionsAsync("?sort=version:asc");

        // Assert
        items.Select(item => item.Version).ShouldBe(["46.5", "47", "48"]);
    }

    [Fact]
    public async Task List_WithSortDetectedAtAscending_OrdersOldestFirst()
    {
        // Arrange
        await SeedAsync("47.0", Now, GameVersionStatus.Unprocessed);
        await SeedAsync("47.1", Now.AddDays(1), GameVersionStatus.Unprocessed);
        await SeedAsync("48.0", Now.AddDays(2), GameVersionStatus.Unprocessed);

        // Act
        GameVersionResponse[] items = await ListVersionsAsync("?sort=detectedAt:asc");

        // Assert
        items.Select(item => item.Version).ShouldBe(["47", "47.1", "48"]);
    }

    [Fact]
    public async Task List_WithUnknownSortKey_FallsBackToDetectedAtAscending()
    {
        // Arrange: falls back to DetectedAt ascending, unlike the newest-first default with no sort.
        await SeedAsync("47.0", Now, GameVersionStatus.Unprocessed);
        await SeedAsync("48.0", Now.AddDays(1), GameVersionStatus.Unprocessed);

        // Act
        GameVersionResponse[] items = await ListVersionsAsync("?sort=banana");

        // Assert
        items.Select(item => item.Version).ShouldBe(["47", "48"]);
    }

    [Theory]
    [InlineData(",")]
    [InlineData(":desc")]
    public async Task List_WithASortThatNamesNoKey_OrdersNewestFirst(string sort)
    {
        // Arrange
        await SeedAsync("47.0", Now, GameVersionStatus.Unprocessed);
        await SeedAsync("47.1", Now.AddDays(1), GameVersionStatus.Unprocessed);
        await SeedAsync("48.0", Now.AddDays(2), GameVersionStatus.Unprocessed);

        // Act
        GameVersionResponse[] items = await ListVersionsAsync($"?sort={sort}");

        // Assert
        items.Select(item => item.Version).ShouldBe(["48", "47.1", "47"]);
    }

    [Fact]
    public async Task List_WhenEmpty_ReturnsEmptyCollection()
    {
        // Arrange
        using HttpClient client = TranslatorClient();

        // Act
        HttpResponseMessage response = await client.GetAsync(Route);
        CollectionResponse<GameVersionResponse>? body =
            await response.Content.ReadFromJsonAsync<CollectionResponse<GameVersionResponse>>(JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldNotBeNull();
        body.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task List_WithoutToken_ShouldReturn401()
    {
        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<GameVersionResponse[]> ListVersionsAsync(string queryString)
    {
        using HttpClient client = TranslatorClient();
        HttpResponseMessage response = await client.GetAsync($"{Route}{queryString}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        CollectionResponse<GameVersionResponse>? body =
            await response.Content.ReadFromJsonAsync<CollectionResponse<GameVersionResponse>>(JsonOptions);
        body.ShouldNotBeNull();
        return body.Items.ToArray();
    }

    private async Task SeedAsync(string version, DateTimeOffset detectedAt, GameVersionStatus status)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create(version).Value, detectedAt, []).Value;
        switch (status)
        {
            case GameVersionStatus.Processed:
                gameVersion.MarkAsProcessed();
                break;
            case GameVersionStatus.Superseded:
                gameVersion.MarkSuperseded();
                break;
        }

        dbContext.GameVersions.Add(gameVersion);
        await dbContext.SaveChangesAsync();
    }

    private HttpClient TranslatorClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator));
        return client;
    }
}

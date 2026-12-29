using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.GameVersions;

[Collection("TranslationApi")]
public sealed class RenumberGameVersionTests : IAsyncLifetime
{
    private const string Route = "/api/v1/game-versions";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;

    [Theory]
    [InlineData(GameVersionStatus.Unprocessed)]
    [InlineData(GameVersionStatus.Processed)]
    [InlineData(GameVersionStatus.Superseded)]
    public async Task Renumber_AVersionOfAnyStatus_ShouldReturn200AndStoreOnlyTheNewNumber(GameVersionStatus status)
    {
        // Arrange
        using HttpClient admin = ClientForRole(AuthConstants.Roles.Admin);
        await SeedVersionAsync("48.7", Now);
        GameVersionId id = await SeedVersionAsync("50", Now.AddDays(1), status);

        // Act
        HttpResponseMessage response = await RenumberAsync(admin, id.Value, "49.2.0");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        GameVersionResponse expected = new(id, "49.2", Now.AddDays(1), status);
        (await response.Content.ReadFromJsonAsync<GameVersionResponse>(JsonOptions)).ShouldBeEquivalentTo(expected);
        (await GetVersionAsync(admin, id.Value)).ShouldBeEquivalentTo(expected);
    }

    [Theory]
    [InlineData("48.7", "GameVersionEntity.LotroNotationVersion.AlreadyTaken")]
    [InlineData("48.7.0", "GameVersionEntity.LotroNotationVersion.AlreadyTaken")]
    [InlineData("48.2", "GameVersionEntity.NotHigherThanEarlierVersions")]
    [InlineData("50.4", "GameVersionEntity.NotLowerThanLaterVersions")]
    public async Task Renumber_ToANumberThatDoesNotFit_ShouldReturn422AndKeepTheOldNumber(string number, string expectedCode)
    {
        // Arrange: the literal errorCodes are the wire contract the Frontend's Polish text is keyed on, so
        // a rename must fail here.
        using HttpClient admin = ClientForRole(AuthConstants.Roles.Admin);
        await SeedVersionAsync("48.7", Now);
        GameVersionId id = await SeedVersionAsync("50", Now.AddDays(1));
        await SeedVersionAsync("50.3", Now.AddDays(2));

        // Act
        HttpResponseMessage response = await RenumberAsync(admin, id.Value, number);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe(expectedCode);
        (await GetVersionAsync(admin, id.Value)).Version.ShouldBe("50");
    }

    [Theory]
    [InlineData("  ", "GameVersions.Validation")]
    [InlineData("123.456.7890", "GameVersions.Validation")]
    [InlineData("banana", "GameVersionEntity.LotroNotationVersion.InvalidFormat")]
    [InlineData("49.2.0.1", "GameVersionEntity.LotroNotationVersion.MoreSegmentsThanAllowed")]
    public async Task Renumber_ToATextThatIsNoVersion_ShouldReturn400(string number, string expectedCode)
    {
        // Arrange
        using HttpClient admin = ClientForRole(AuthConstants.Roles.Admin);
        GameVersionId id = await SeedVersionAsync("50", Now);

        // Act
        HttpResponseMessage response = await RenumberAsync(admin, id.Value, number);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe(expectedCode);
    }

    [Fact]
    public async Task Renumber_WithNoVersionInTheBody_ShouldReturn400()
    {
        // Arrange
        using HttpClient admin = ClientForRole(AuthConstants.Roles.Admin);
        GameVersionId id = await SeedVersionAsync("50", Now);

        // Act
        HttpResponseMessage response = await admin.PutAsJsonAsync($"{Route}/{id.Value}/version", new { });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await GetVersionAsync(admin, id.Value)).Version.ShouldBe("50");
    }

    [Fact]
    public async Task Renumber_UnknownId_ShouldReturn404()
    {
        // Arrange
        using HttpClient admin = ClientForRole(AuthConstants.Roles.Admin);

        // Act
        HttpResponseMessage response = await RenumberAsync(admin, Guid.NewGuid(), "49.2");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Renumber_WhenAnotherRequestDeletesTheVersionMeanwhile_ShouldReturn409()
    {
        // Arrange: the delete is not committed yet, so the correction still reads the row and then waits for
        // its lock.
        using HttpClient admin = ClientForRole(AuthConstants.Roles.Admin);
        GameVersionId id = await SeedVersionAsync("50", Now);
        await using NpgsqlConnection otherRequest = await OpenConnectionAsync();
        await using NpgsqlTransaction delete = await otherRequest.BeginTransactionAsync();
        await using NpgsqlCommand command = new("DELETE FROM translation.\"GameVersions\"", otherRequest, delete);
        await command.ExecuteNonQueryAsync();

        // Act
        Task<HttpResponseMessage> correction = RenumberAsync(admin, id.Value, "49.2");
        await WaitUntilAStatementWaitsForALockAsync();
        await delete.CommitAsync();
        HttpResponseMessage response = await correction;

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(response)).ShouldBe("Db.ConcurrencyConflict");
    }

    [Fact]
    public async Task Renumber_AsTranslator_ShouldReturn403AndKeepTheOldNumber()
    {
        // Arrange
        using HttpClient translator = ClientForRole(AuthConstants.Roles.Translator);
        GameVersionId id = await SeedVersionAsync("50", Now);

        // Act
        HttpResponseMessage response = await RenumberAsync(translator, id.Value, "49.2");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetVersionAsync(translator, id.Value)).Version.ShouldBe("50");
    }

    [Fact]
    public async Task Renumber_WithoutToken_ShouldReturn401()
    {
        // Act
        HttpResponseMessage response = await RenumberAsync(_factory.CreateClient(), Guid.NewGuid(), "49.2");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task MistypedVersion_AfterAnImport_CanBeCorrectedAndItsNumberUsedByTheRealUpdate()
    {
        // Arrange: hole 4 of #722. The admin types 50 for 49.2 and imports into it.
        using HttpClient admin = ClientForRole(AuthConstants.Roles.Admin);
        Guid mistypedId = await RegisterVersionAsync(admin, "50");
        (await ImportAsync(admin, mistypedId, Line(1, "Alpha"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Or the import's own count could run after the correction and hide a missing one.
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Act
        HttpResponseMessage correction = await RenumberAsync(admin, mistypedId, "49.2");
        await _factory.WaitForArtifactRebuildQuiesceAsync();
        GameVersionId versionOfTheRow = await GetIntroducedInVersionAsync(gossipId: 1);
        PublicProgressResponse? progress =
            await _factory.CreateClient().GetFromJsonAsync<PublicProgressResponse>("/api/v1/progress", JsonOptions);
        HttpResponseMessage registration = await admin.PostAsJsonAsync(Route, new RegisterGameVersionRequest("50"));
        GameVersionResponse? real = await registration.Content.ReadFromJsonAsync<GameVersionResponse>(JsonOptions);
        Guid realId = real.ShouldNotBeNull().Id.Value;
        HttpResponseMessage import = await ImportAsync(admin, realId, Line(1, "Alpha"), Line(2, "Beta"));

        // Assert: the row still points at the same version, which now has the right number.
        correction.StatusCode.ShouldBe(HttpStatusCode.OK);
        versionOfTheRow.Value.ShouldBe(mistypedId);
        (await GetVersionAsync(admin, mistypedId)).Version.ShouldBe("49.2");
        progress.ShouldNotBeNull().CurrentGameVersion.ShouldBe("49.2");
        registration.StatusCode.ShouldBe(HttpStatusCode.Created);
        import.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GetVersionAsync(admin, realId)).Status.ShouldBe(GameVersionStatus.Processed);
        (await GetIntroducedInVersionAsync(gossipId: 2)).Value.ShouldBe(realId);
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\" CASCADE;");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public RenumberGameVersionTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Task<HttpResponseMessage> RenumberAsync(HttpClient client, Guid id, string number)
        => client.PutAsJsonAsync($"{Route}/{id}/version", new RenumberGameVersionRequest(number));

    private static async Task<Guid> RegisterVersionAsync(HttpClient admin, string version)
    {
        HttpResponseMessage response = await admin.PostAsJsonAsync(Route, new RegisterGameVersionRequest(version));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        GameVersionResponse? body = await response.Content.ReadFromJsonAsync<GameVersionResponse>(JsonOptions);
        return body.ShouldNotBeNull().Id.Value;
    }

    private static async Task<HttpResponseMessage> ImportAsync(HttpClient admin, Guid versionId, params string[] lines)
    {
        ByteArrayContent fileContent = new(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using MultipartFormDataContent form = new() { { fileContent, "file", "exported.txt" } };

        return await admin.PostAsync($"{Route}/{versionId}/import", form);
    }

    private static string Line(int gossipId, string text) => $"620756992||{gossipId}||{text}||NULL||NULL||1";

    private static async Task<GameVersionResponse> GetVersionAsync(HttpClient client, Guid id)
    {
        GameVersionResponse? version = await client.GetFromJsonAsync<GameVersionResponse>($"{Route}/{id}", JsonOptions);
        return version.ShouldNotBeNull();
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync();
        using JsonDocument document = await JsonDocument.ParseAsync(stream);
        return document.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private async Task<GameVersionId> GetIntroducedInVersionAsync(int gossipId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.FragmentKey.GossipId == gossipId);
        return row.IntroducedInVersion;
    }

    private async Task<GameVersionId> SeedVersionAsync(
        string version,
        DateTimeOffset detectedAt,
        GameVersionStatus status = GameVersionStatus.Unprocessed)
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

        return gameVersion.Id;
    }

    private async Task WaitUntilAStatementWaitsForALockAsync()
    {
        await using NpgsqlConnection watcher = await OpenConnectionAsync();
        await using NpgsqlCommand command =
            new(
                "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock')",
                watcher);

        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await command.ExecuteScalarAsync(limit.Token) is not true)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), limit.Token);
        }
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        NpgsqlConnection connection = new(dbContext.Database.GetConnectionString());
        await connection.OpenAsync();
        return connection;
    }

    private HttpClient ClientForRole(string role)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(role));
        return client;
    }
}

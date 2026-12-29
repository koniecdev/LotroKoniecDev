using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Progress;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Progress;

/// <summary>
/// Pins the landing page's public progress endpoint (#309). Every test calls it without a token, because
/// being open to anyone is the point.
/// </summary>
[Collection("TranslationApi")]
public sealed class GetPublicProgressTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string SeederDisplayName = "Seed Author";
    private static readonly DateTimeOffset Now = new(2026, 7, 3, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private readonly Dictionary<TranslationId, Func<ApplicationWriteDbContext, Translation, Task>> _seedSteps = [];
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public GetPublicProgressTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create(SeederDisplayName).Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Progress_WithEmptyCatalog_ShouldReturnZerosAndNoVersion()
    {
        // Act
        PublicProgressResponse progress = await ProgressAsync();

        // Assert
        progress.Total.ShouldBe(0);
        progress.Translated.ShouldBe(0);
        progress.Approved.ShouldBe(0);
        // The seeded base version is still Unprocessed.
        progress.CurrentGameVersion.ShouldBeNull();
    }

    [Fact]
    public async Task Progress_WithMixedStatuses_ShouldBucketEachCounter()
    {
        // Arrange: one untranslated, two drafts, three approved, one invalidated (NeedsReview).
        await SeedAsync(
            Row(1, "a"),
            Row(2, "b", TranslationStatus.Draft),
            Row(3, "c", TranslationStatus.Draft),
            Row(4, "d", TranslationStatus.Approved),
            Row(5, "e", TranslationStatus.Approved),
            Row(6, "f", TranslationStatus.Approved),
            Row(7, "g", TranslationStatus.NeedsReview));

        // Act
        PublicProgressResponse progress = await ProgressAsync();

        // Assert
        progress.Total.ShouldBe(7);
        progress.Translated.ShouldBe(6);
        progress.Approved.ShouldBe(3);
    }

    [Fact]
    public async Task Progress_ShouldLeaveOutTheRowsWithNothingToTranslate()
    {
        // Arrange
        await SeedAsync(Row(1, "a"), Row(2, "b", TranslationStatus.Approved), Row(3, " "), Row(4, "TBD"));

        // Act
        PublicProgressResponse progress = await ProgressAsync();

        // Assert
        progress.Total.ShouldBe(2);
        progress.Translated.ShouldBe(1);
        progress.Approved.ShouldBe(1);
    }

    [Fact]
    public async Task Progress_ShouldExcludeSoftRemovedRowsFromEveryCounter()
    {
        // Arrange
        await SeedAsync(
            Row(1, "kept", TranslationStatus.Approved),
            Row(2, "removed-approved", TranslationStatus.Approved, removed: true),
            Row(3, "removed-untranslated", removed: true));

        // Act
        PublicProgressResponse progress = await ProgressAsync();

        // Assert
        progress.Total.ShouldBe(1);
        progress.Translated.ShouldBe(1);
        progress.Approved.ShouldBe(1);
    }

    [Fact]
    public async Task Progress_WithProcessedVersions_ShouldReturnTheNewestProcessedOne()
    {
        // Arrange: the newest version is only detected, so the newest processed one counts.
        await SeedVersionAsync("47.2", Now.AddDays(-30), processed: true);
        await SeedVersionAsync("48.1", Now.AddDays(-1), processed: true);
        await SeedVersionAsync("48.2", Now, processed: false);

        // Act
        PublicProgressResponse progress = await ProgressAsync();

        // Assert
        progress.CurrentGameVersion.ShouldBe("48.1");
    }

    [Fact]
    public async Task Progress_WhenTheHighestProcessedNumberWasRegisteredFirst_ShouldStillReturnIt()
    {
        // Arrange
        await SeedVersionAsync("48.10", Now.AddDays(-30), processed: true);
        await SeedVersionAsync("48.9", Now.AddDays(-1), processed: true);

        // Act
        PublicProgressResponse progress = await ProgressAsync();

        // Assert
        progress.CurrentGameVersion.ShouldBe("48.10");
    }

    [Fact]
    public async Task Progress_WithOnlyUnprocessedVersions_ShouldReturnNullVersion()
    {
        // Arrange: the InitializeAsync base version is already Unprocessed; add another one.
        await SeedVersionAsync("48.3", Now, processed: false);

        // Act
        PublicProgressResponse progress = await ProgressAsync();

        // Assert
        progress.CurrentGameVersion.ShouldBeNull();
    }

    [Fact]
    public async Task Progress_OnceHeld_ShouldSendNoQueryToTheDatabase()
    {
        // Arrange: the held numbers have no expiry, so there is no time to move forward (#1954).
        await SeedAsync(Row(1, "a", TranslationStatus.Approved), Row(2, "b"));
        PublicProgressResponse first = await ProgressAsync();
        _factory.ReadContextSqlRecorder.Clear();
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        PublicProgressResponse second = await ProgressAsync();

        // Assert: only the recorded SQL can prove there was no query.
        second.ShouldBe(first);
        _factory.ReadContextSqlRecorder.Commands.ShouldBeEmpty();
        _factory.WriteContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    [Fact]
    public async Task Progress_AfterAnApproval_ShouldReturnTheNewNumbersOnceTheRebuildEnded()
    {
        // Arrange
        Translation waiting = Row(1, "a", TranslationStatus.Draft);
        await SeedAsync(waiting, Row(2, "b", TranslationStatus.Draft), Row(3, "c"));
        PublicProgressResponse before = await ProgressAsync();

        // Act
        HttpResponseMessage response = await AdminClient().PostAsJsonAsync(
            $"/api/v1/translations/{waiting.Id.Value}/approve",
            new ApproveTranslationRequest(waiting.WaitingProposal!.Id.Value, waiting.UpdatedAt));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe(new PublicProgressResponse(Total: 3, Translated: 2, Approved: 0, CurrentGameVersion: null));
        (await ProgressAsync()).ShouldBe(before with { Approved = 1 });
    }

    [Fact]
    public async Task Progress_AfterABulkApproval_ShouldReturnTheNewNumbersOnceTheRebuildEnded()
    {
        // Arrange
        Translation[] waiting = [Row(1, "a", TranslationStatus.Draft), Row(2, "b", TranslationStatus.Draft)];
        await SeedAsync(waiting);
        PublicProgressResponse before = await ProgressAsync();

        // Act
        HttpResponseMessage response = await AdminClient().PostAsJsonAsync(
            "/api/v1/translations/approve",
            new BulkApproveTranslationsRequest([.. waiting.Select(row =>
                new BulkApproveTranslationItem(row.Id.Value, row.WaitingProposal!.Id.Value, row.UpdatedAt))]));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe(new PublicProgressResponse(Total: 2, Translated: 2, Approved: 0, CurrentGameVersion: null));
        (await ProgressAsync()).ShouldBe(before with { Approved = 2 });
    }

    [Fact]
    public async Task Progress_AfterASave_ShouldReturnTheNewNumbersOnceTheCountEnded()
    {
        // Arrange
        Translation row = Row(1, "a");
        await SeedAsync(row, Row(2, "b"));
        PublicProgressResponse before = await ProgressAsync();

        // Act
        HttpResponseMessage response = await AdminClient().SaveTranslatedTextAsync(
            row.Id, "Polski", await _factory.ShownTextTagAsync(row.Id));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe(new PublicProgressResponse(Total: 2, Translated: 0, Approved: 0, CurrentGameVersion: null));
        (await ProgressAsync()).ShouldBe(before with { Translated = 1 });
    }

    [Fact]
    public async Task Progress_AfterACopyIntoIdenticalRows_ShouldReturnTheNewNumbersOnceTheCountEnded()
    {
        // Arrange
        Translation row = Row(1, "same");
        await SeedAsync(row, Row(2, "same"), Row(3, "same"), Row(4, "other"));
        PublicProgressResponse before = await ProgressAsync();

        // Act
        HttpResponseMessage response = await AdminClient().SendWithTextTagAsync(
            HttpMethod.Post,
            $"/api/v1/translations/{row.Id.Value}/fill-identical",
            new FillIdenticalTranslationsRequest("Polski"),
            await _factory.ShownTextTagAsync(row.Id));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe(new PublicProgressResponse(Total: 4, Translated: 0, Approved: 0, CurrentGameVersion: null));
        (await ProgressAsync()).ShouldBe(before with { Translated = 3 });
    }

    [Fact]
    public async Task Progress_AfterAnImport_ShouldReturnTheNewNumbersAndTheNewVersionOnceTheRebuildEnded()
    {
        // Arrange
        PublicProgressResponse before = await ProgressAsync();
        ByteArrayContent file = new(Encoding.UTF8.GetBytes(
            $"{FileId}||1||Alpha||NULL||NULL||1\n{FileId}||2||Beta||NULL||NULL||1"));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using MultipartFormDataContent form = new() { { file, "file", "exported.txt" } };

        // Act
        HttpResponseMessage response =
            await AdminClient().PostAsync($"/api/v1/game-versions/{_versionId.Value}/import", form);
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe(new PublicProgressResponse(Total: 0, Translated: 0, Approved: 0, CurrentGameVersion: null));
        (await ProgressAsync()).ShouldBe(before with { Total = 2, CurrentGameVersion = "48" });
    }

    [Fact]
    public async Task Progress_AfterACorrectedVersionNumber_ShouldReturnTheCorrectedOneOnceTheCountEnded()
    {
        // Arrange
        GameVersionId mistypedId = await SeedVersionAsync("50", Now.AddDays(1), processed: true);
        PublicProgressResponse before = await ProgressAsync();

        // Act
        HttpResponseMessage response = await AdminClient().PutAsJsonAsync(
            $"/api/v1/game-versions/{mistypedId.Value}/version", new RenumberGameVersionRequest("49.2"));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.CurrentGameVersion.ShouldBe("50");
        (await ProgressAsync()).CurrentGameVersion.ShouldBe("49.2");
    }

    private HttpClient AdminClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin, subject: Guid.NewGuid()));
        return client;
    }

    /// <summary>Never attaches a bearer token.</summary>
    private async Task<PublicProgressResponse> ProgressAsync()
    {
        HttpResponseMessage response = await _factory.CreateClient().GetAsync("/api/v1/progress");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PublicProgressResponse>(JsonOptions))!;
    }

    private async Task<GameVersionId> SeedVersionAsync(string notation, DateTimeOffset detectedAt, bool processed)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create(notation).Value, detectedAt, []).Value;
        if (processed)
        {
            gameVersion.MarkAsProcessed().IsSuccess.ShouldBeTrue();
        }

        dbContext.GameVersions.Add(gameVersion);
        await dbContext.SaveChangesAsync();
        return gameVersion.Id;
    }

    /// <summary>
    /// The rows first, then each row's proposal steps: a new row and its first proposal point at each other,
    /// so EF cannot insert both in one save.
    /// </summary>
    private async Task SeedAsync(params Translation[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.Translations.AddRange(rows);
        await dbContext.SaveChangesAsync();

        foreach (Translation row in rows)
        {
            if (_seedSteps.Remove(row.Id, out Func<ApplicationWriteDbContext, Translation, Task>? steps))
            {
                await steps(dbContext, row);
                await dbContext.SaveChangesAsync();
            }
        }
    }

    private Translation Row(
        int gossipId,
        string source,
        TranslationStatus status = TranslationStatus.Untranslated,
        bool removed = false,
        int fileId = FileId)
    {
        Translation row = Translation.Create(
            FragmentKey.Create(fileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            _versionId,
            Now).Value;

        _seedSteps[row.Id] = async (dbContext, seeded) =>
        {
            switch (status)
            {
                case TranslationStatus.Draft:
                    await dbContext.SeedProposalAsync(seeded, "Polski tekst", _seederId, Now);
                    break;
                case TranslationStatus.Approved:
                    await dbContext.SeedApprovedTextAsync(seeded, "Polski tekst", _seederId, _seederId, Now);
                    break;
                case TranslationStatus.NeedsReview:
                    await dbContext.SeedProposalAsync(seeded, "Polski tekst", _seederId, Now);
                    seeded.ApplySourceChange(TranslationSource.Create($"{source} (reworded)", null, null).Value, _versionId, Now);
                    break;
            }

            if (removed)
            {
                seeded.MarkRemoved(_versionId, Now);
            }
        };

        return row;
    }
}

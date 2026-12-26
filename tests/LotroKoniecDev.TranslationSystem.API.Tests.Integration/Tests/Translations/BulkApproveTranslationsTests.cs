using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

[Collection("TranslationApi")]
public sealed class BulkApproveTranslationsTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string BulkApproveRoute = "/api/v1/translations/approve";
    private const string FileRoute = "/api/v1/translation-files/pl";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public BulkApproveTranslationsTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task BulkApprove_AWaitingProposalAndTheLiveTextOfANeedsReviewRow_ShouldApproveBothAndPublish()
    {
        // Arrange
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        BulkApproveTranslationItem needsReview = await SeedAsync(gossipId: 2, SeedStatus.NeedsReview, polish: "Stary polski");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft, needsReview]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        (_, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (download, content) => download.IsSuccessStatusCode
                && content.Contains($"{FileId}||1||Witaj||NULL||NULL||1")
                && content.Contains($"{FileId}||2||Stary polski||NULL||NULL||1"));

        // Assert
        response.EnsureSuccessStatusCode();
        summary.ShouldNotBeNull();
        summary.Requested.ShouldBe(2);
        summary.Approved.ShouldBe(2);
        summary.Skipped.ShouldBe(0);
        file.ShouldContain($"{FileId}||1||Witaj||NULL||NULL||1");
        file.ShouldContain($"{FileId}||2||Stary polski||NULL||NULL||1");
    }

    [Fact]
    public async Task BulkApprove_TheWaitingChangeOfAnApprovedRow_ShouldReplaceTheLiveTextInTheFile()
    {
        // Arrange: „Poprawka czeka”, a newer text over a live one (spec 0014).
        BulkApproveTranslationItem change = await SeedAsync(gossipId: 1, SeedStatus.ApprovedWithAChangeWaiting, polish: "Stary");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([change]), JsonOptions);

        (_, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (download, content) => download.IsSuccessStatusCode && content.Contains($"{FileId}||1||Nowy||NULL||NULL||1"));

        // Assert
        response.EnsureSuccessStatusCode();
        file.ShouldNotContain($"{FileId}||1||Stary||");
    }

    [Fact]
    public async Task BulkApprove_WithApprovableUntranslatedAndUnknownRows_ShouldApproveOnlyTheApprovableOne()
    {
        // Arrange: one stale or unknown row must never fail the batch.
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        BulkApproveTranslationItem untranslated = await SeedAsync(gossipId: 2, SeedStatus.Untranslated, polish: null);
        BulkApproveTranslationItem unknown = new(Guid.NewGuid(), Guid.NewGuid(), Now);
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft, untranslated, unknown]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        response.EnsureSuccessStatusCode();
        summary.ShouldNotBeNull();
        summary.Requested.ShouldBe(3);
        summary.Approved.ShouldBe(1);
        summary.Skipped.ShouldBe(2);
    }

    [Fact]
    public async Task BulkApprove_ARowWhoseEnglishAnImportChangedAfterTheListWasLoaded_ShouldSkipIt()
    {
        // Arrange: the proposal still waits; only the time tells that the list showed the old English.
        BulkApproveTranslationItem shown = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        await ChangeTheEnglishAsync(shown.Id);
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([shown]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        response.EnsureSuccessStatusCode();
        summary!.Approved.ShouldBe(0);
        summary.Skipped.ShouldBe(1);
        (await StatusOfAsync(shown.Id)).ShouldBe(TranslationStatus.NeedsReview);
    }

    [Fact]
    public async Task BulkApprove_ATextWithAnotherMarkerCountThanTheNewEnglish_ShouldSkipAndCountItAndApproveTheRest()
    {
        // Arrange: the list shows the new English and its time, so only the marker count is wrong (#1524).
        BulkApproveTranslationItem fitting = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        BulkApproveTranslationItem changed = await SeedAsync(gossipId: 2, SeedStatus.NeedsReview, polish: "Stary polski");
        await ChangeTheEnglishAsync(changed.Id, "Hello, <--DO_NOT_TOUCH!-->");
        BulkApproveTranslationItem mismatched = changed with { UpdatedAt = await StoredUpdatedAtAsync(changed.Id) };
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([mismatched, fitting]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        summary.ShouldBe(new BulkApproveTranslationsResponse(Requested: 2, Approved: 1, Skipped: 1));
        (await StatusOfAsync(mismatched.Id)).ShouldBe(TranslationStatus.NeedsReview);
        (await StatusOfAsync(fitting.Id)).ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public async Task BulkApprove_ARowThatChangedSinceTheListWasLoaded_ShouldSkipItAndApproveNothing()
    {
        // Arrange: a newer save replaced the text the list showed.
        BulkApproveTranslationItem shown = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        await SaveAgainAsync(shown.Id, "Witajcie");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([shown]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        response.EnsureSuccessStatusCode();
        summary!.Approved.ShouldBe(0);
        summary.Skipped.ShouldBe(1);
        (await StatusOfAsync(shown.Id)).ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task BulkApprove_WhenAnotherWriteChangesASelectedRowAfterTheRead_ShouldReturn409AndApproveNoRow()
    {
        // Arrange: a save lands on row 2 after the batch read its rows and before its write. The batch is one
        // transaction, so it fails as a whole (ADR-0078 §6); a change before the request is a skip instead.
        BulkApproveTranslationItem first = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        BulkApproveTranslationItem second = await SeedAsync(gossipId: 2, SeedStatus.Draft, polish: "Żegnaj");
        OtherWriteBeforeTheRowIsSaved interceptor = new(second.Id, _ => SaveAgainAsync(second.Id, "Żegnajcie"));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([first, second]), JsonOptions);

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("Db.ConcurrencyConflict");
        (await StatusOfAsync(first.Id)).ShouldBe(TranslationStatus.Draft);
        (await StatusOfAsync(second.Id)).ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task BulkApprove_ARetryWhoseFirstAttemptTookEffect_ShouldSkipAndCountItsRows()
    {
        // Arrange: a repeat changes nothing, so its rows are skipped and the summary shows the real state.
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient client = AdminClient(Guid.NewGuid());
        (await client.PostAsJsonAsync(BulkApproveRoute, new BulkApproveTranslationsRequest([draft]), JsonOptions))
            .EnsureSuccessStatusCode();

        // Act
        HttpResponseMessage retry = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await retry.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        retry.EnsureSuccessStatusCode();
        summary!.Requested.ShouldBe(1);
        summary.Approved.ShouldBe(0);
        summary.Skipped.ShouldBe(1);
    }

    [Fact]
    public async Task BulkApprove_WithOneRowTwice_ShouldCountTheRowOnce()
    {
        // Arrange: only the first item for a row counts, so approved + skipped = requested (INV-8.12).
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        BulkApproveTranslationItem sameRowAgain = draft with { ProposalId = Guid.NewGuid() };
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft, sameRowAgain]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        summary!.Requested.ShouldBe(1);
        summary.Approved.ShouldBe(1);
        summary.Skipped.ShouldBe(0);
    }

    [Fact]
    public async Task BulkApprove_ARowWhoseStampDiffersFromItsLastChange_ShouldApproveIt()
    {
        // Arrange
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        await _factory.SetProposalStampAsync(draft.Id, Now.AddHours(-5));
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        summary!.Approved.ShouldBe(1);
        summary.Skipped.ShouldBe(0);
    }

    [Fact]
    public async Task BulkApprove_WhenNoRowIsApprovable_ShouldReturnZeroApproved()
    {
        // Arrange: publishing nothing is still a success.
        BulkApproveTranslationItem untranslated = await SeedAsync(gossipId: 1, SeedStatus.Untranslated, polish: null);
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([untranslated]), JsonOptions);
        BulkApproveTranslationsResponse? summary =
            await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions);

        // Assert
        response.EnsureSuccessStatusCode();
        summary.ShouldNotBeNull();
        summary.Approved.ShouldBe(0);
        summary.Skipped.ShouldBe(1);
    }

    [Fact]
    public async Task BulkApprove_WithNoItems_ShouldReturn400()
    {
        // Arrange
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([]), JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BulkApprove_WithMoreThanOneHundredItems_ShouldReturn400()
    {
        // Arrange: the cap is the list's largest page size.
        BulkApproveTranslationItem[] items = [.. Enumerable.Range(0, 101)
            .Select(_ => new BulkApproveTranslationItem(Guid.NewGuid(), Guid.NewGuid(), Now))];
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest(items), JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BulkApprove_AsReviewer_ShouldReturn403()
    {
        // Arrange: the right to approve comes in #1368, not with the role (#1488).
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient client = ReviewerClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft]), JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BulkApprove_AsTranslator_ShouldReturn403()
    {
        // Arrange
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft]), JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BulkApprove_WithoutToken_ShouldReturn401()
    {
        // Arrange
        BulkApproveTranslationItem draft = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");

        // Act
        HttpResponseMessage response = await _factory.CreateClient().PostAsJsonAsync(
            BulkApproveRoute, new BulkApproveTranslationsRequest([draft]), JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task BulkApprove_WithNullItemsBody_ShouldReturn400()
    {
        // Arrange: a null items field must give a 400, never a 500.
        using HttpClient client = AdminClient(Guid.NewGuid());
        using StringContent body = new("""{"items":null}""");
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        // Act
        HttpResponseMessage response = await client.PostAsync(BulkApproveRoute, body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("""{"items":[null]}""")]
    [InlineData("""{"items":[{"id":"0193c4a1-2b3c-7d4e-8f50-61728394a5b6","proposalId":"0193c4a1-2b3c-7d4e-8f50-61728394a5b7","updatedAt":"2026-11-28T12:00:00Z"},null]}""")]
    public async Task BulkApprove_WithANullItem_ShouldReturn400(string json)
    {
        // Arrange: the JSON reader gives a null element, which must give a 400, never a 500.
        using HttpClient client = AdminClient(Guid.NewGuid());
        using StringContent body = new(json);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        // Act
        HttpResponseMessage response = await client.PostAsync(BulkApproveRoute, body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static async Task<string?> ErrorCodeOfAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private enum SeedStatus
    {
        Untranslated,
        Draft,
        NeedsReview,
        ApprovedWithAChangeWaiting,
    }

    /// <summary>
    /// Seeds a row and returns the item a list loaded now would post for it: the waiting proposal, else the
    /// live text of a row in "Do ponownego sprawdzenia", and the row's stored <c>UpdatedAt</c>.
    /// </summary>
    private async Task<BulkApproveTranslationItem> SeedAsync(int gossipId, SeedStatus status, string? polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;

        Guid proposalId = Guid.NewGuid();
        switch (status)
        {
            case SeedStatus.Draft:
                proposalId = (await dbContext.SeedProposalAsync(row, polish!, _seederId, Now)).Id.Value;
                break;
            case SeedStatus.NeedsReview:
                proposalId = (await dbContext.SeedApprovedTextAsync(row, polish!, _seederId, _seederId, Now)).Id.Value;
                row.ApplySourceChange(TranslationSource.Create("English reworded", null, null).Value, _versionId, Now.AddMinutes(1));
                break;
            case SeedStatus.ApprovedWithAChangeWaiting:
                await dbContext.SeedApprovedTextAsync(row, polish!, _seederId, _seederId, Now);
                proposalId = (await dbContext.SeedProposalAsync(row, "Nowy", _seederId, Now.AddMinutes(1))).Id.Value;
                break;
        }

        await dbContext.SaveRowFirstAsync(row);
        return new BulkApproveTranslationItem(row.Id.Value, proposalId, row.UpdatedAt);
    }

    private async Task SaveAgainAsync(Guid id, string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == TranslationId.FromValue(id));
        await dbContext.SeedProposalAsync(row, polish, _seederId, Now.AddHours(1));
    }

    /// <summary>The import's write of a changed English, through the same domain method the import uses.</summary>
    private async Task ChangeTheEnglishAsync(Guid id, string english = "English changed by an import")
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == TranslationId.FromValue(id));
        row.ApplySourceChange(
            TranslationSource.Create(english, null, null).Value, _versionId, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync();
    }

    private async Task<DateTimeOffset> StoredUpdatedAtAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations
            .Where(translation => translation.Id == TranslationId.FromValue(id))
            .Select(translation => translation.UpdatedAt)
            .SingleAsync();
    }

    private async Task<TranslationStatus> StatusOfAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations
            .Where(translation => translation.Id == TranslationId.FromValue(id))
            .Select(translation => translation.Status)
            .SingleAsync();
    }

    private HttpClient AdminClient(Guid subject) => AdminClient(_factory, subject);

    private static HttpClient AdminClient(WebApplicationFactory<Program> host, Guid subject)
    {
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin, AuthConstants.Scopes.Api, subject));
        return client;
    }

    private HttpClient ReviewerClient(Guid subject)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TranslationSystemApiFactory.CreateAccessTokenWithRoles(
                subject, AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer));
        return client;
    }

    private HttpClient TranslatorClient(Guid subject)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator, AuthConstants.Scopes.Api, subject));
        return client;
    }
}

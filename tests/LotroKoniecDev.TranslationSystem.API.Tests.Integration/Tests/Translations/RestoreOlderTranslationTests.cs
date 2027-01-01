using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

/// <summary>
/// The restore: an approve that names an older approved proposal of the row (#50, spec 0014), against real
/// PostgreSQL.
/// </summary>
[Collection("TranslationApi")]
public sealed class RestoreOlderTranslationTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string FileRoute = "/api/v1/translation-files/pl";
    private const string AuthorName = "Seed Author";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;
    private Guid _seederSubject;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create(AuthorName).Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
        _seederSubject = seeder.IdentityId.Value;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Restore_AnOlderApprovedText_ShouldReturn204AndPutItBackIntoTheGameFile()
    {
        // Arrange
        SeededRow row = await SeedAsync();
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // The rebuild runs in the background (PERF-04), so poll.
        (_, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (download, content) => download.IsSuccessStatusCode && content.Contains($"{FileId}||1||Stary||NULL||NULL||1"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationDetailResponse body = await DetailAsync(client, row.Id);
        body.Status.ShouldBe(TranslationStatus.Approved);
        body.TranslatedText.ShouldBe("Stary");
        file.ShouldContain($"{FileId}||1||Stary||NULL||NULL||1");
    }

    [Theory]
    [InlineData("Stary")]
    [InlineData("Nowy")]
    public async Task Restore_OneOfTwoOlderApprovedTexts_ShouldPutTheNamedOneBack(string polish)
    {
        // Arrange: a third approved text is live, so two older ones can be put back.
        SeededRow row = await SeedAsync((dbContext, translation) =>
            dbContext.SeedApprovedTextAsync(translation, "Najnowszy", _seederId, _seederId, Now.AddHours(3)));
        using HttpClient client = AdminClient(Guid.NewGuid());
        PaginationResponse<TranslationHistoryEntryResponse> history = await HistoryAsync(client, row.Id);
        Guid versionId = history.Items.Single(entry => entry.Proposal!.Text == polish).Proposal!.Id.Value;

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(versionId, row.UpdatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await DetailAsync(client, row.Id)).TranslatedText.ShouldBe(polish);
    }

    [Fact]
    public async Task Restore_WhileAProposalWaits_ShouldShowAsANewApprovedEntryAndKeepTheProposalWaiting()
    {
        // Arrange
        SeededRow row = await SeedAsync((dbContext, translation) =>
            dbContext.SeedProposalAsync(translation, "Czeka", _seederId, Now.AddHours(3)));
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await DetailAsync(client, row.Id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Czeka");
        PaginationResponse<TranslationHistoryEntryResponse> history = await HistoryAsync(client, row.Id);
        history.TotalCount.ShouldBe(4);
        TranslationHistoryEntryResponse restore = history.Items.First();
        restore.Author.DisplayName.ShouldBe(AuthorName);
        TranslationHistoryProposalResponse proposal = restore.Proposal.ShouldNotBeNull();
        proposal.Text.ShouldBe("Stary");
        proposal.Origin.ShouldBe(TranslationProposalOrigin.OlderVersionPutBack);
        proposal.Outcome.ShouldBe(TranslationProposalOutcome.Approved);
        proposal.CopiedFromProposalId.ShouldNotBeNull().Value.ShouldBe(row.OlderId);
        proposal.DecidedBy.ShouldNotBeNull().DisplayName.ShouldBe(TranslationSystemApiFactory.TestUserDisplayName);
        proposal.IsLive.ShouldBeTrue();
        history.Items.Single(entry => entry.Proposal!.Text == "Czeka").Proposal!.Outcome.ShouldBe(TranslationProposalOutcome.Waiting);
    }

    [Fact]
    public async Task Restore_ByTheAuthorOfThatVersion_ShouldReturn204()
    {
        // Arrange: a text that was in the game may be put back by its own author (spec 0014 Q9 (b)).
        SeededRow row = await SeedAsync();
        using HttpClient client = AdminClient(_seederSubject);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationProposalResponse live = (await DetailAsync(client, row.Id)).LiveProposal.ShouldNotBeNull();
        live.Text.ShouldBe("Stary");
        live.Author.Id.ShouldBe(_seederId);
        live.DecidedBy.ShouldNotBeNull().Id.ShouldBe(_seederId);
    }

    [Fact]
    public async Task Restore_OnARowInNeedsReview_ShouldClearTheInvalidation()
    {
        // Arrange
        SeededRow row = await SeedAsync((dbContext, translation) => ChangeTheEnglishAsync(dbContext, translation, "English reworded"));
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationDetailResponse body = await DetailAsync(client, row.Id);
        body.Status.ShouldBe(TranslationStatus.Approved);
        body.PreviousSourceText.ShouldBeNull();
        body.TranslatedText.ShouldBe("Stary");
    }

    [Fact]
    public async Task Restore_ARepeatThatAlreadyTookEffect_ShouldReturn204AndAddNoSecondCopy()
    {
        // Arrange: the website retries a write whose answer was lost (spec 0014, "Retries").
        SeededRow row = await SeedAsync();
        using HttpClient client = AdminClient(Guid.NewGuid());
        (await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest())).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Act
        HttpResponseMessage repeat = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // Assert
        repeat.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await HistoryAsync(client, row.Id)).TotalCount.ShouldBe(3);
    }

    [Fact]
    public async Task Restore_FromAPageLoadedBeforeANewerTextWasApproved_ShouldReturn409AndChangeNothing()
    {
        // Arrange
        SeededRow page = await SeedAsync();
        await ApproveANewerTextAsync(page.Id, "Najnowszy");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(page.Id), page.RestoreRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.StaleProposal");
        (await DetailAsync(client, page.Id)).TranslatedText.ShouldBe("Najnowszy");
        (await HistoryAsync(client, page.Id)).TotalCount.ShouldBe(3);
    }

    [Fact]
    public async Task Restore_AReplacedProposal_ShouldReturn409AndChangeNothing()
    {
        // Arrange: nobody approved this draft, so it was never in the game.
        SeededRow row = await SeedAsync();
        using HttpClient client = AdminClient(Guid.NewGuid());
        Guid replacedId = await SaveTwiceAsync(row.Id);
        DateTimeOffset updatedAt = (await DetailAsync(client, row.Id)).UpdatedAt;

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(replacedId, updatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.StaleProposal");
        (await DetailAsync(client, row.Id)).TranslatedText.ShouldBe("Nowy");
    }

    [Fact]
    public async Task Restore_ATextThatWasSentBack_ShouldReturn409AndChangeNothing()
    {
        // Arrange
        Guid sentBackId = Guid.Empty;
        SeededRow row = await SeedAsync(async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Odesłany", _seederId, Now.AddHours(4));
            Translator reviewer = Translator.Create(
                IdentityId.Create(), DisplayName.Create("Reviewer").Value, email: null, Now).Value;
            dbContext.Translators.Add(reviewer);
            sentBackId = (await dbContext.SeedRejectionAsync(translation, "Termin", reviewer.Id, Now.AddHours(5))).Id.Value;
        });
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(sentBackId, row.UpdatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.StaleProposal");
        (await DetailAsync(client, row.Id)).TranslatedText.ShouldBe("Nowy");
    }

    [Fact]
    public async Task Restore_AnApprovedProposalOfAnotherRow_ShouldReturn409AndChangeNothing()
    {
        // Arrange
        SeededRow row = await SeedAsync();
        SeededRow other = await SeedAsync(gossipId: 2);
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(other.OlderId, row.UpdatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await DetailAsync(client, row.Id)).TranslatedText.ShouldBe("Nowy");
    }

    [Fact]
    public async Task Restore_TheTextThatIsInTheGame_ShouldReturn409AndAddNothing()
    {
        // Arrange
        SeededRow row = await SeedAsync();
        using HttpClient client = AdminClient(Guid.NewGuid());
        Guid liveId = (await DetailAsync(client, row.Id)).LiveProposal!.Id.Value;

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(liveId, row.UpdatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await HistoryAsync(client, row.Id)).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Restore_ATextWhoseMarkerCountDiffersFromTheEnglish_ShouldReturn400AndChangeNothing()
    {
        // Arrange: the English got a marker after the older text was approved (owner decision on #1524).
        SeededRow row = await SeedAsync((dbContext, translation) =>
            ChangeTheEnglishAsync(dbContext, translation, "English with <--DO_NOT_TOUCH!-->"));
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        TranslationDetailResponse body = await DetailAsync(client, row.Id);
        body.Status.ShouldBe(TranslationStatus.NeedsReview);
        body.TranslatedText.ShouldBe("Nowy");
        (await HistoryAsync(client, row.Id)).TotalCount.ShouldBe(2);
    }

    [Fact]
    public async Task Restore_OnARemovedRow_ShouldReturn422()
    {
        // Arrange
        SeededRow row = await SeedAsync(async (dbContext, translation) =>
        {
            translation.MarkRemoved(_versionId, Now.AddHours(3));
            await dbContext.SaveChangesAsync();
        });
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Theory]
    [InlineData(AuthConstants.Roles.Translator)]
    [InlineData(AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer)]
    public async Task Restore_WithoutTheAdminRole_ShouldReturn403AndChangeNothing(params string[] roles)
    {
        // Arrange: a reviewer may restore from #1368 on.
        SeededRow row = await SeedAsync();
        using HttpClient client = ClientWithRoles(Guid.NewGuid(), roles);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.RestoreRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await DetailAsync(client, row.Id)).TranslatedText.ShouldBe("Nowy");
    }

    [Fact]
    public async Task BulkApprove_AnOlderApprovedText_ShouldSkipIt()
    {
        // Arrange: a bulk approve takes only what the list shows, never an older version (spec 0014).
        SeededRow row = await SeedAsync();
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/v1/translations/approve",
            new BulkApproveTranslationsRequest([new BulkApproveTranslationItem(row.Id, row.OlderId, row.UpdatedAt)]));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        BulkApproveTranslationsResponse summary =
            (await response.Content.ReadFromJsonAsync<BulkApproveTranslationsResponse>(JsonOptions)).ShouldNotBeNull();
        summary.ShouldBe(new BulkApproveTranslationsResponse(Requested: 1, Approved: 0, Skipped: 1));
        (await DetailAsync(client, row.Id)).TranslatedText.ShouldBe("Nowy");
    }

    public RestoreOlderTranslationTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static string ApproveRoute(Guid id) => $"/api/v1/translations/{id}/approve";

    private static async Task<string?> ErrorCodeOfAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private static async Task<TranslationDetailResponse> DetailAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id}", JsonOptions))!;

    private static async Task<PaginationResponse<TranslationHistoryEntryResponse>> HistoryAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<PaginationResponse<TranslationHistoryEntryResponse>>(
            $"/api/v1/translations/{id}/history", JsonOptions))!;

    private Task<SeededRow> SeedAsync(int gossipId = 1) =>
        SeedAsync(static (_, _) => Task.CompletedTask, gossipId);

    /// <summary>
    /// A row whose live text "Nowy" took the place of the approved text "Stary", and then <paramref name="after"/>.
    /// </summary>
    private async Task<SeededRow> SeedAsync(Func<ApplicationWriteDbContext, Translation, Task> after, int gossipId = 1)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;
        TranslationProposal older = await dbContext.SeedApprovedTextAsync(row, "Stary", _seederId, _seederId, Now);
        await dbContext.SeedApprovedTextAsync(row, "Nowy", _seederId, _seederId, Now.AddHours(1));
        await after(dbContext, row);

        return new SeededRow(row.Id.Value, older.Id.Value, row.UpdatedAt);
    }

    private async Task ChangeTheEnglishAsync(ApplicationWriteDbContext dbContext, Translation row, string english)
    {
        row.ApplySourceChange(TranslationSource.Create(english, null, null).Value, _versionId, Now.AddHours(3));
        await dbContext.SaveChangesAsync();
    }

    private async Task ApproveANewerTextAsync(Guid id, string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == TranslationId.FromValue(id));
        await dbContext.SeedApprovedTextAsync(row, polish, _seederId, _seederId, Now.AddHours(4));
    }

    /// <summary>Two saves, so the second one replaces the first. Returns the replaced proposal.</summary>
    private async Task<Guid> SaveTwiceAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == TranslationId.FromValue(id));
        TranslationProposal replaced = await dbContext.SeedProposalAsync(row, "Szkic", _seederId, Now.AddHours(4));
        await dbContext.SeedProposalAsync(row, "Drugi szkic", _seederId, Now.AddHours(5));
        return replaced.Id.Value;
    }

    private HttpClient AdminClient(Guid subject) => ClientWithRoles(subject, AuthConstants.Roles.Admin);

    private HttpClient ClientWithRoles(Guid subject, params string[] roles)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessTokenWithRoles(subject, roles));
        return client;
    }

    /// <summary>
    /// A seeded row with the older approved proposal and the <c>UpdatedAt</c> a page loaded now would show.
    /// </summary>
    private sealed record SeededRow(Guid Id, Guid OlderId, DateTimeOffset UpdatedAt)
    {
        public ApproveTranslationRequest RestoreRequest() => new(OlderId, UpdatedAt);
    }
}

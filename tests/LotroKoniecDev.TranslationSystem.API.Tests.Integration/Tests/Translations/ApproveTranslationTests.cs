using System.Net.Http.Headers;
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
public sealed class ApproveTranslationTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string FileRoute = "/api/v1/translation-files/pl";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public ApproveTranslationTests(TranslationSystemApiFactory factory)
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

        // The submitter's foreign key target must exist (ADR-0004).
        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Approve_TheWaitingProposal_ShouldReturn204StampApproverAndPublish()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        TranslationDetailResponse? body = await (await client.GetAsync($"/api/v1/translations/{row.Id}"))
            .Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);

        // The rebuild runs in the background (PERF-04), so poll.
        (_, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (download, content) => download.IsSuccessStatusCode && content.Contains($"{FileId}||1||Witaj||NULL||NULL||1"));

        // Assert: the approver is the provisioned Translator with the token's display name.
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        body.ShouldNotBeNull();
        body.Status.ShouldBe(TranslationStatus.Approved);
        body.Approver.ShouldNotBeNull();
        body.Approver.DisplayName.ShouldBe(TranslationSystemApiFactory.TestUserDisplayName);
        body.LiveProposal.ShouldNotBeNull().Id.Value.ShouldBe(row.ProposalId!.Value);
        body.WaitingProposal.ShouldBeNull();
        file.ShouldContain($"{FileId}||1||Witaj||NULL||NULL||1");
    }

    [Fact]
    public async Task Approve_TheLiveTextOfANeedsReviewRow_ShouldClearInvalidationAddAnApprovedCopyAndReappearInDownload()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 2, SeedStatus.NeedsReview, polish: "Stary polski");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        TranslationDetailResponse? body = await (await client.GetAsync($"/api/v1/translations/{row.Id}"))
            .Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        (_, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            FileRoute,
            (download, content) => download.IsSuccessStatusCode && content.Contains($"{FileId}||2||Stary polski||NULL||NULL||1"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        body!.Status.ShouldBe(TranslationStatus.Approved);
        body.PreviousSourceText.ShouldBeNull();
        TranslationProposalResponse live = body.LiveProposal.ShouldNotBeNull();
        live.Id.Value.ShouldNotBe(row.ProposalId!.Value);
        live.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        live.Author.DisplayName.ShouldBe("Seed Author");
        file.ShouldContain($"{FileId}||2||Stary polski||NULL||NULL||1");
    }

    [Fact]
    public async Task Approve_WithoutTranslation_ShouldReturn422()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 3, SeedStatus.Untranslated, polish: null);
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Approve_OnRemovedRow_ShouldReturn422()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 4, SeedStatus.DraftThenRemoved, polish: "Gamma");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Approve_ForUnknownId_ShouldReturn404()
    {
        // Arrange
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(Guid.NewGuid()), new ApproveTranslationRequest(Guid.NewGuid(), Now));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Approve_WithoutABody_ShouldReturn400AndApproveNothing()
    {
        // Arrange: an approve names the proposal and the time the page showed (spec 0014).
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsync(ApproveRoute(row.Id), null);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await StatusOfAsync(row.Id)).ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task Approve_FromAPageLoadedBeforeTheRowChanged_ShouldReturn409AndApproveNothing()
    {
        // Arrange: a newer save replaced the text the reviewer saw.
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        await SaveAgainAsync(row.Id, "Witajcie", Now.AddHours(1));
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.StaleProposal");
        (await StatusOfAsync(row.Id)).ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task Approve_WhenAnotherApproveLandsAfterTheRowWasRead_ShouldReturn409ConcurrencyConflictAndKeepTheOtherApproval()
    {
        // Arrange: another admin approves the same proposal after this request read the row and before its
        // write. The row and its proposals are read in one statement, so the row's xmin refuses the write.
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        OtherWriteBeforeTheRowIsSaved interceptor = new(row.Id, _ => ApproveOutOfBandAsync(row.Id));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("Db.ConcurrencyConflict");
        (await ApprovedByOfAsync(row.Id)).ShouldBe(_seederId);
        (await ApprovedProposalCountAsync(row.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task Approve_FromAPageLoadedBeforeAnImportChangedTheEnglish_ShouldReturn409AlthoughTheProposalStillWaits()
    {
        // Arrange: only the time tells that the reviewer saw the text under the old English.
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        await ChangeTheEnglishAsync(row.Id);
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.StaleProposal");
        (await StatusOfAsync(row.Id)).ShouldBe(TranslationStatus.NeedsReview);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Approve_ATextWithAnotherMarkerCountThanTheNewEnglish_ShouldReturn400AndChangeNothing(bool theLiveText)
    {
        // Arrange: the page shows the new English and its time, so the approve is not stale (#1524).
        SeededRow row = await SeedAsync(
            gossipId: 1, theLiveText ? SeedStatus.NeedsReview : SeedStatus.Draft, polish: "Witaj");
        await ChangeTheEnglishAsync(row.Id, "Hello, <--DO_NOT_TOUCH!-->");
        DateTimeOffset updatedAt = await StoredUpdatedAtAsync(row.Id);
        int approvedBefore = await ApprovedProposalCountAsync(row.Id);
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(row.ProposalId!.Value, updatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        (await StatusOfAsync(row.Id)).ShouldBe(TranslationStatus.NeedsReview);
        (await StoredUpdatedAtAsync(row.Id)).ShouldBe(updatedAt);
        (await ApprovedProposalCountAsync(row.Id)).ShouldBe(approvedBefore);
    }

    [Fact]
    public async Task Approve_AReplacedProposalWithTheRowsCurrentTime_ShouldReturn409()
    {
        // Arrange: the time fits, but the proposal is no longer the one waiting.
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        DateTimeOffset updatedAt = await SaveAgainAsync(row.Id, "Witajcie", Now.AddHours(1));
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(row.ProposalId!.Value, updatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.StaleProposal");
    }

    [Fact]
    public async Task Approve_AProposalOfAnotherRow_ShouldReturn409()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        SeededRow other = await SeedAsync(gossipId: 2, SeedStatus.Draft, polish: "Inny");
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(other.ProposalId!.Value, row.UpdatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await StatusOfAsync(other.Id)).ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task Approve_ARepeatThatAlreadyTookEffect_ShouldReturn204AndAddNoSecondHistoryRow()
    {
        // Arrange: the website retries a write whose answer was lost (spec 0014, "Retries").
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        Guid subject = Guid.NewGuid();
        using HttpClient client = AdminClient(subject);
        (await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest())).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Act
        HttpResponseMessage repeat = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        repeat.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ApprovedProposalCountAsync(row.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task Approve_ARepeatOfTheCallersOwnApprovalAgain_ShouldReturn204AndNameTheCopiedProposal()
    {
        // Arrange: the website retries an approval again whose answer was lost (spec 0014, "Retries").
        SeededRow row = await SeedAsync(gossipId: 2, SeedStatus.NeedsReview, polish: "Stary polski");
        using HttpClient client = AdminClient(Guid.NewGuid());
        (await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest())).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Act
        HttpResponseMessage repeat = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        TranslationDetailResponse body = (await (await client.GetAsync($"/api/v1/translations/{row.Id}"))
            .Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;

        // Assert: the seeded live text and one copy, no second copy.
        repeat.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ApprovedProposalCountAsync(row.Id)).ShouldBe(2);
        TranslationProposalResponse live = body.LiveProposal.ShouldNotBeNull();
        live.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        live.CopiedFromProposalId.ShouldNotBeNull().Value.ShouldBe(row.ProposalId!.Value);
    }

    [Fact]
    public async Task Approve_ARepeatByAnotherAdmin_ShouldReturn409()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient first = AdminClient(Guid.NewGuid());
        (await first.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest())).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using HttpClient second = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await second.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Approve_ARetryAfterAnImportMadeTheRowNeedsReview_ShouldReturn204AndKeepTheStatus()
    {
        // Arrange: the approve took effect, its answer was lost, and an import changed the English before the
        // retry. The retry must not approve the old Polish under the new English (spec 0014, "Retries").
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        Guid subject = Guid.NewGuid();
        using HttpClient client = AdminClient(subject);
        (await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest())).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ChangeTheEnglishAsync(row.Id);

        // Act
        HttpResponseMessage retry = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        retry.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await StatusOfAsync(row.Id)).ShouldBe(TranslationStatus.NeedsReview);
        (await ApprovedProposalCountAsync(row.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task Approve_FromAPageLoadedAfterTheCallersOwnApproval_ShouldReturn409OnceTheRowChanged()
    {
        // Arrange: the caller decided the live text before this page was loaded, so a later change makes the
        // page stale; it is not a repeat (spec 0014, "Retries").
        SeededRow row = await SeedAsync(gossipId: 2, SeedStatus.NeedsReview, polish: "Stary polski");
        Guid subject = Guid.NewGuid();
        using HttpClient client = AdminClient(subject);
        (await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest())).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationDetailResponse page = (await (await client.GetAsync($"/api/v1/translations/{row.Id}"))
            .Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;
        await ChangeTheEnglishAsync(row.Id);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(
            ApproveRoute(row.Id), new ApproveTranslationRequest(page.LiveProposal!.Id.Value, page.UpdatedAt));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await StatusOfAsync(row.Id)).ShouldBe(TranslationStatus.NeedsReview);
    }

    [Fact]
    public async Task Approve_OnARowWhoseStampDiffersFromItsLastChange_ShouldApprove()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        await _factory.SetProposalStampAsync(row.Id, Now.AddHours(-5));
        using HttpClient client = AdminClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await StatusOfAsync(row.Id)).ShouldBe(TranslationStatus.Approved);
    }

    [Fact]
    public async Task Approve_AsReviewer_ShouldReturn403()
    {
        // Arrange: the right to approve comes in #1368, not with the role (#1488).
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient client = ReviewerClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Approve_AsTranslator_ShouldReturn403()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Approve_WithoutToken_ShouldReturn401()
    {
        // Arrange
        SeededRow row = await SeedAsync(gossipId: 1, SeedStatus.Draft, polish: "Witaj");

        // Act
        HttpResponseMessage response = await _factory.CreateClient().PostAsJsonAsync(ApproveRoute(row.Id), row.ApproveRequest());

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static string ApproveRoute(Guid id) => $"/api/v1/translations/{id}/approve";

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
        DraftThenRemoved,
    }

    /// <summary>
    /// A seeded row with the proposal a reviewer would see (the waiting one, else the live one) and the
    /// <c>UpdatedAt</c> a page loaded now would show.
    /// </summary>
    private sealed record SeededRow(Guid Id, Guid? ProposalId, DateTimeOffset UpdatedAt)
    {
        public ApproveTranslationRequest ApproveRequest() => new(ProposalId ?? Guid.NewGuid(), UpdatedAt);
    }

    private async Task<SeededRow> SeedAsync(int gossipId, SeedStatus status, string? polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;

        Guid? proposalId = null;
        switch (status)
        {
            case SeedStatus.Draft:
                proposalId = (await dbContext.SeedProposalAsync(row, polish!, _seederId, Now)).Id.Value;
                break;
            case SeedStatus.NeedsReview:
                proposalId = (await dbContext.SeedApprovedTextAsync(row, polish!, _seederId, _seederId, Now)).Id.Value;
                row.ApplySourceChange(TranslationSource.Create("English reworded", null, null).Value, _versionId, Now.AddMinutes(1));
                break;
            case SeedStatus.DraftThenRemoved:
                proposalId = (await dbContext.SeedProposalAsync(row, polish!, _seederId, Now)).Id.Value;
                row.MarkRemoved(_versionId, Now.AddMinutes(1));
                break;
        }

        await dbContext.SaveRowFirstAsync(row);
        return new SeededRow(row.Id.Value, proposalId, await StoredUpdatedAtAsync(row.Id.Value));
    }

    /// <summary>A second save through the domain, as the save endpoint makes it.</summary>
    private async Task<DateTimeOffset> SaveAgainAsync(Guid id, string polish, DateTimeOffset at)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == TranslationId.FromValue(id));
        await dbContext.SeedProposalAsync(row, polish, _seederId, at);
        return await StoredUpdatedAtAsync(id);
    }

    /// <summary>Another admin's approve of the waiting proposal, on a context without the test's interceptor.</summary>
    private async Task ApproveOutOfBandAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == TranslationId.FromValue(id));
        await dbContext.SeedApprovalAsync(row, _seederId, Now.AddHours(1));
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

    private async Task<TranslatorId?> ApprovedByOfAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations
            .Where(translation => translation.Id == TranslationId.FromValue(id))
            .Select(translation => translation.ApprovedById)
            .SingleAsync();
    }

    private async Task<int> ApprovedProposalCountAsync(Guid id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.TranslationProposals.CountAsync(proposal =>
            proposal.TranslationId == TranslationId.FromValue(id) && proposal.Outcome == TranslationProposalOutcome.Approved);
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

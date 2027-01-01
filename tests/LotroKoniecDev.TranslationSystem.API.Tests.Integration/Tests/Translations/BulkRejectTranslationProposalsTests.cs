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

/// <summary>One send-back of many rows, each with its own reason (#1345, spec 0014).</summary>
[Collection("TranslationApi")]
public sealed class BulkRejectTranslationProposalsTests : IAsyncLifetime
{
    private const string BulkRoute = "/api/v1/translations/reject";
    private const int FileId = 620756992;
    private const string ListRoute = "/api/v1/translations";
    private const string Reason = "Ustalony termin to „Elf wysokiego rodu”.";
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;

    // New ones for every test: the API keeps a profile's id in memory, and each test makes the profiles again.
    private readonly Guid _authorSubject = Guid.CreateVersion7();
    private readonly Guid _reviewerSubject = Guid.CreateVersion7();
    private GameVersionId _versionId;
    private TranslatorId _authorId;
    private TranslatorId _reviewerId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        Translator author = Translator.Create(
            IdentityId.Create(_authorSubject), DisplayName.Create("Anna").Value, email: null, Now).Value;
        Translator reviewer = Translator.Create(
            IdentityId.Create(_reviewerSubject), DisplayName.Create("Artur").Value, email: null, Now).Value;
        dbContext.GameVersions.Add(gameVersion);
        dbContext.Translators.AddRange(author, reviewer);
        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _authorId = author.Id;
        _reviewerId = reviewer.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task BulkReject_SeveralRows_ShouldSendEachBackWithItsOwnReason()
    {
        // Arrange
        Translation first = await SeedWaitingAsync(1);
        Translation second = await SeedWaitingAsync(2);

        // Act
        HttpResponseMessage response = await SendAsync(
            Reviewer(), Item(first, "Pierwszy powód"), Item(second, "Drugi powód"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SummaryOfAsync(response)).ShouldBe(new BulkRejectTranslationProposalsResponse(2, 2, 0, 0));
        (await DetailAsync(first.Id)).RejectedProposal.ShouldNotBeNull().RejectionReason.ShouldBe("Pierwszy powód");
        (await DetailAsync(second.Id)).RejectedProposal.ShouldNotBeNull().RejectionReason.ShouldBe("Drugi powód");
    }

    [Fact]
    public async Task BulkReject_RowsItMayNotTake_ShouldSkipAndCountThemAndSendTheRestBack()
    {
        // Arrange
        Translation waiting = await SeedWaitingAsync(1);
        Translation own = await SeedWaitingAsync(2, _reviewerId);
        Translation replaced = await SeedWaitingAsync(3);
        BulkRejectTranslationProposalItem stale = Item(replaced, Reason);
        await UpdateRowAsync(replaced.Id, (dbContext, row) =>
            dbContext.SeedProposalAsync(row, "Elf", _authorId, Now.AddMinutes(1)));
        Translation removed = await SeedAsync(4, async (dbContext, row) =>
        {
            await dbContext.SeedProposalAsync(row, "Wysoki elf", _authorId, Now);
            row.MarkRemoved(_versionId, Now.AddMinutes(1));
        });
        BulkRejectTranslationProposalItem unknown = new(Guid.NewGuid(), Guid.NewGuid(), Reason);

        // Act
        HttpResponseMessage response = await SendAsync(
            Reviewer(), Item(own, Reason), stale, Item(removed, Reason), unknown, Item(waiting, Reason));

        // Assert
        (await SummaryOfAsync(response)).ShouldBe(new BulkRejectTranslationProposalsResponse(5, 1, 4, 1));
        (await DetailAsync(waiting.Id)).RejectedProposal.ShouldNotBeNull();
        (await DetailAsync(own.Id)).WaitingProposal.ShouldNotBeNull();
        (await DetailAsync(replaced.Id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Elf");
        (await DetailAsync(removed.Id)).RejectedProposal.ShouldBeNull();
    }

    [Theory]
    [InlineData("", "TranslationProposalEntity.RejectionReason.NullOrEmpty")]
    [InlineData(null, "TranslationProposalEntity.RejectionReason.NullOrEmpty")]
    [InlineData("too long", "TranslationProposalEntity.RejectionReason.LongerThanAllowed")]
    public async Task BulkReject_WithOneBadReason_ShouldReturn400AndSendNothingBack(string? reason, string expectedCode)
    {
        // Arrange
        Translation first = await SeedWaitingAsync(1);
        Translation second = await SeedWaitingAsync(2);
        string? bad = reason is "too long" ? new string('ż', 1001) : reason;

        // Act
        HttpResponseMessage response = await SendAsync(Reviewer(), Item(first, Reason), Item(second, bad!));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorCodeOfAsync(response)).ShouldBe(expectedCode);
        (await DetailAsync(first.Id)).WaitingProposal.ShouldNotBeNull();
        (await DetailAsync(second.Id)).WaitingProposal.ShouldNotBeNull();
    }

    [Fact]
    public async Task BulkReject_ARetryWhoseFirstAttemptTookEffect_ShouldSkipItsRowsAndKeepTheFirstReason()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);
        BulkRejectTranslationProposalItem item = Item(row, "Pierwszy powód");
        HttpClient reviewer = Reviewer();
        (await SendAsync(reviewer, item)).EnsureSuccessStatusCode();

        // Act
        HttpResponseMessage retry = await SendAsync(reviewer, item with { Reason = "Drugi powód" });

        // Assert
        (await SummaryOfAsync(retry)).ShouldBe(new BulkRejectTranslationProposalsResponse(1, 0, 1, 0));
        (await DetailAsync(row.Id)).RejectedProposal.ShouldNotBeNull().RejectionReason.ShouldBe("Pierwszy powód");
    }

    [Fact]
    public async Task BulkReject_OneRowTwice_ShouldCountItOnceWithItsFirstReason()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);

        // Act
        HttpResponseMessage response = await SendAsync(Reviewer(), Item(row, "Pierwszy powód"), Item(row, "Drugi powód"));

        // Assert
        (await SummaryOfAsync(response)).ShouldBe(new BulkRejectTranslationProposalsResponse(1, 1, 0, 0));
        (await DetailAsync(row.Id)).RejectedProposal.ShouldNotBeNull().RejectionReason.ShouldBe("Pierwszy powód");
    }

    [Fact]
    public async Task BulkReject_WhenAnotherWriteChangesARowAfterTheRead_ShouldReturn409AndSendNothingBack()
    {
        // Arrange
        Translation first = await SeedWaitingAsync(1);
        Translation second = await SeedWaitingAsync(2);
        OtherWriteBeforeTheRowIsSaved interceptor = new(second.Id.Value, _ => UpdateRowAsync(second.Id, (dbContext, row) =>
            dbContext.SeedProposalAsync(row, "Elf", _authorId, Now.AddMinutes(1))));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await SendAsync(
            ClientFor(host, _reviewerSubject, AuthConstants.Roles.Admin), Item(first, Reason), Item(second, Reason));

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("Db.ConcurrencyConflict");
        (await DetailAsync(first.Id)).WaitingProposal.ShouldNotBeNull();
        (await DetailAsync(second.Id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Elf");
    }

    [Fact]
    public async Task BulkReject_WhenTheCommitLandsButItsAnswerIsLost_ShouldCountTheRowsAsSentBack()
    {
        // Arrange
        Translation first = await SeedWaitingAsync(1);
        Translation second = await SeedWaitingAsync(2);
        LoseTheFirstCommit interceptor = new(
            afterTheCommit: true, context => context.ChangeTracker.Entries<TranslationProposal>().Any());
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await SendAsync(
            ClientFor(host, _reviewerSubject, AuthConstants.Roles.Admin), Item(first, Reason), Item(second, Reason));

        // Assert
        interceptor.Commits.ShouldBe(1);
        (await SummaryOfAsync(response)).ShouldBe(new BulkRejectTranslationProposalsResponse(2, 2, 0, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task BulkReject_WithNoItemsOrMoreThanOneHundred_ShouldReturn400(int count)
    {
        // Arrange
        BulkRejectTranslationProposalItem[] items = [.. Enumerable.Range(0, count)
            .Select(_ => new BulkRejectTranslationProposalItem(Guid.NewGuid(), Guid.NewGuid(), Reason))];

        // Act
        HttpResponseMessage response = await SendAsync(Reviewer(), items);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorCodeOfAsync(response)).ShouldBe("Translations.Validation");
    }

    [Theory]
    [InlineData("""{"items":null}""")]
    [InlineData("""{"items":[null]}""")]
    [InlineData("""{"items":[{"translationId":"0193c4a1-2b3c-7d4e-8f50-61728394a5b6","reason":"Powód"}]}""")]
    [InlineData("""{"items":[{"proposalId":"0193c4a1-2b3c-7d4e-8f50-61728394a5b6","reason":"Powód"}]}""")]
    public async Task BulkReject_WithAMissingPart_ShouldReturn400(string json)
    {
        // Arrange: the JSON reader fills a missing part with a null or an empty id, which must never give a 500.
        using StringContent body = new(json);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        // Act
        HttpResponseMessage response = await Reviewer().PostAsync(BulkRoute, body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(AuthConstants.Roles.Translator)]
    [InlineData(AuthConstants.Roles.Reviewer)]
    public async Task BulkReject_WithoutTheAdminRole_ShouldReturn403AndSendNothingBack(string role)
    {
        // Arrange: a reviewer gets the right in #1368.
        Translation row = await SeedWaitingAsync(1);

        // Act
        HttpResponseMessage response = await SendAsync(ClientFor(Guid.NewGuid(), role), Item(row, Reason));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await DetailAsync(row.Id)).WaitingProposal.ShouldNotBeNull();
    }

    [Fact]
    public async Task BulkReject_WithoutAToken_ShouldReturn401()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);

        // Act
        HttpResponseMessage response = await SendAsync(_factory.CreateClient(), Item(row, Reason));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    public BulkRejectTranslationProposalsTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static BulkRejectTranslationProposalItem Item(Translation row, string reason) =>
        new(row.Id.Value, row.WaitingProposalId!.Value.Value, reason);

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, params BulkRejectTranslationProposalItem[] items) =>
        client.PostAsJsonAsync(BulkRoute, new BulkRejectTranslationProposalsRequest(items), JsonOptions);

    private static async Task<BulkRejectTranslationProposalsResponse?> SummaryOfAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<BulkRejectTranslationProposalsResponse>(JsonOptions);
    }

    private static async Task<string?> ErrorCodeOfAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private async Task<Translation> SeedAsync(
        long gossipId,
        Func<ApplicationWriteDbContext, Translation, Task> steps,
        string english = "High Elf")
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(english, null, null).Value,
            _versionId,
            Now).Value;

        await dbContext.SaveRowFirstAsync(row);
        await steps(dbContext, row);
        await dbContext.SaveChangesAsync();
        return row;
    }

    private Task<Translation> SeedWaitingAsync(long gossipId, TranslatorId? author = null) =>
        SeedAsync(gossipId, (dbContext, row) => dbContext.SeedProposalAsync(row, "Wysoki elf", author ?? _authorId, Now));

    private async Task UpdateRowAsync(TranslationId id, Func<ApplicationWriteDbContext, Translation, Task> change)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        await change(dbContext, row);
        await dbContext.SaveChangesAsync();
    }

    private async Task<TranslationDetailResponse> DetailAsync(TranslationId id) =>
        (await ClientFor(_authorSubject, AuthConstants.Roles.Translator)
            .GetFromJsonAsync<TranslationDetailResponse>($"{ListRoute}/{id.Value}", JsonOptions))!;

    private HttpClient Reviewer() => ClientFor(_reviewerSubject, AuthConstants.Roles.Admin);

    private HttpClient ClientFor(Guid subject, params string[] roles) => ClientFor(_factory, subject, roles);

    private static HttpClient ClientFor(WebApplicationFactory<Program> host, Guid subject, params string[] roles)
    {
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessTokenWithRoles(subject, roles));
        return client;
    }
}

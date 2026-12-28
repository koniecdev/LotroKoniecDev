using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.Bulk;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

/// <summary>
/// The flows spec 0014 adds across the endpoints: „Poprawka czeka”, "Tylko moje" on the proposals and two
/// saves at once. Every case that writes one row twice moves the clock: a fixed clock would hide the
/// stale-page cases.
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationProposalFlowTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string Route = "/api/v1/translations";
    private const int ConcurrentRequests = 8;
    private const string StampAtColumn = "ProposalStampAt";
    private const string StampNeedsReviewColumn = "ProposalStampNeedsReview";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;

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
    public async Task List_WithChangeWaiting_ShouldReturnOnlyApprovedRowsWithANewerWaitingProposal()
    {
        // Arrange
        Translation change = await SeedAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Stary", _seederId, _seederId, Now);
            await dbContext.SeedProposalAsync(row, "Nowy", _seederId, Now.AddMinutes(1));
        });
        await SeedAsync(2, (dbContext, row) => dbContext.SeedApprovedTextAsync(row, "Tylko zatwierdzony", _seederId, _seederId, Now));
        await SeedAsync(3, (dbContext, row) => dbContext.SeedProposalAsync(row, "Szkic", _seederId, Now));

        // Act
        PaginationResponse<TranslationListItemResponse> page = await ListAsync(
            Guid.NewGuid(), AuthConstants.Roles.Translator, new ListTranslationsRequest(ChangeWaiting: true));

        // Assert
        TranslationListItemResponse item = page.Items.ShouldHaveSingleItem();
        item.Id.ShouldBe(change.Id);
        item.Status.ShouldBe(TranslationStatus.Approved);
        item.TranslatedText.ShouldBe("Stary");
        item.ProposalToApprove.ShouldNotBeNull().Text.ShouldBe("Nowy");
    }

    [Fact]
    public async Task List_WithChangeWaiting_ShouldListARowWhoseStampDiffersFromItsLastChange()
    {
        // Arrange
        Translation change = await SeedAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Stary", _seederId, _seederId, Now);
            await dbContext.SeedProposalAsync(row, "Nowy", _seederId, Now.AddMinutes(1));
        });
        await _factory.SetProposalStampAsync(change.Id.Value, Now.AddHours(-1));

        // Act
        PaginationResponse<TranslationListItemResponse> page = await ListAsync(
            Guid.NewGuid(), AuthConstants.Roles.Translator, new ListTranslationsRequest(ChangeWaiting: true));

        // Assert
        page.Items.Select(item => item.Id).ShouldBe([change.Id]);
    }

    [Fact]
    public async Task List_Mine_ShouldListTheRowsWhoseShownProposalTheCallerWroteNewestWrittenFirst()
    {
        // Arrange: Anna's live text with Bartek's newer waiting change is Bartek's row now (spec 0014).
        Guid annaSubject = Guid.NewGuid();
        TranslatorId anna = await SeedTranslatorAsync(annaSubject, "Anna");
        TranslatorId bartek = await SeedTranslatorAsync(Guid.NewGuid(), "Bartek");
        Translation older = await SeedAsync(1, (dbContext, row) => dbContext.SeedProposalAsync(row, "Starszy", anna, Now));
        Translation newer = await SeedAsync(2, (dbContext, row) =>
            dbContext.SeedApprovedTextAsync(row, "Nowszy", anna, _seederId, Now.AddMinutes(5)));
        await SeedAsync(3, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Anny", anna, _seederId, Now.AddMinutes(1));
            await dbContext.SeedProposalAsync(row, "Bartka", bartek, Now.AddMinutes(2));
        });

        // Act
        PaginationResponse<TranslationListItemResponse> page = await ListAsync(
            annaSubject, AuthConstants.Roles.Translator, new ListTranslationsRequest(Mine: true));

        // Assert
        page.Items.Select(item => item.Id).ShouldBe([newer.Id, older.Id]);
    }

    [Fact]
    public async Task List_Mine_AnApprovalAgainShouldNotMoveTheRowUp()
    {
        // Arrange: an approval is not a save by the author, so the order keeps the time the text was written
        // (#1491 Q1, spec 0014).
        Guid annaSubject = Guid.NewGuid();
        TranslatorId anna = await SeedTranslatorAsync(annaSubject, "Anna");
        Translation writtenFirst = await SeedAsync(1, (dbContext, row) =>
            dbContext.SeedApprovedTextAsync(row, "Pierwszy", anna, _seederId, Now));
        Translation writtenSecond = await SeedAsync(2, (dbContext, row) =>
            dbContext.SeedProposalAsync(row, "Drugi", anna, Now.AddMinutes(10)));
        await UpdateRowAsync(writtenFirst.Id, async (dbContext, row) =>
        {
            row.ApplySourceChange(TranslationSource.Create("Changed English", null, null).Value, _versionId, Now.AddMinutes(20));
            await dbContext.SaveChangesAsync();
            await dbContext.SeedApprovalAgainAsync(row, _seederId, Now.AddMinutes(30));
        });

        // Act
        PaginationResponse<TranslationListItemResponse> page = await ListAsync(
            annaSubject, AuthConstants.Roles.Translator, new ListTranslationsRequest(Mine: true));

        // Assert
        page.Items.Select(item => item.Id).ShouldBe([writtenSecond.Id, writtenFirst.Id]);
    }

    [Fact]
    public async Task List_Mine_ShouldListTheCallersRowsWhateverTheirStamp()
    {
        // Arrange: one row with a stamp that differs from its last change, one with no stamp.
        Guid annaSubject = Guid.NewGuid();
        TranslatorId anna = await SeedTranslatorAsync(annaSubject, "Anna");
        Translation stampDiffers = await SeedAsync(1, (dbContext, row) =>
            dbContext.SeedApprovedTextAsync(row, "Anny", anna, _seederId, Now));
        Translation noStamp = await SeedAsync(2, (dbContext, row) => dbContext.SeedProposalAsync(row, "Też Anny", anna, Now.AddMinutes(1)));
        await _factory.SetProposalStampAsync(stampDiffers.Id.Value, Now.AddHours(-1));

        // Act
        PaginationResponse<TranslationListItemResponse> annas = await ListAsync(
            annaSubject, AuthConstants.Roles.Translator, new ListTranslationsRequest(Mine: true));

        // Assert
        annas.Items.Select(item => item.Id).ShouldBe([noStamp.Id, stampDiffers.Id]);
    }

    [Fact]
    public async Task List_Mine_AfterThePlaceOfARow_ShouldReturnTheRowsWrittenBeforeIt()
    {
        // Arrange
        Guid annaSubject = Guid.NewGuid();
        TranslatorId anna = await SeedTranslatorAsync(annaSubject, "Anna");
        await SeedAsync(1, (dbContext, row) => dbContext.SeedProposalAsync(row, "Pierwszy", anna, Now));
        await SeedAsync(2, (dbContext, row) => dbContext.SeedProposalAsync(row, "Drugi", anna, Now.AddMinutes(1)));
        await SeedAsync(3, (dbContext, row) => dbContext.SeedProposalAsync(row, "Trzeci", anna, Now.AddMinutes(2)));
        PaginationResponse<TranslationListItemResponse> firstPage = await ListAsync(
            annaSubject, AuthConstants.Roles.Translator, new ListTranslationsRequest(Mine: true));
        string placeOfTheNewest = firstPage.Items.First().Place.ShouldNotBeNull();

        // Act
        PaginationResponse<TranslationListItemResponse> afterIt = await ListAsync(
            annaSubject, AuthConstants.Roles.Translator, new ListTranslationsRequest(Mine: true, After: placeOfTheNewest));

        // Assert
        afterIt.Items.Select(item => item.GossipId).ShouldBe([2L, 1L]);
    }

    [Fact]
    public async Task ConcurrentUpserts_OnARowWithAWaitingProposal_ShouldGiveOneWinnerAndNeverAServerError()
    {
        // Arrange: every save replaces the waiting proposal, so two at once meet the one-waiting index.
        await SeedAsync(1, (dbContext, row) => dbContext.SeedProposalAsync(row, "Pierwszy", _seederId, Now));
        TranslationId id = await _factory.TranslationIdOfAsync(FileId, 1);
        string? pageTag = await _factory.ShownTextTagAsync(id);
        using HttpClient client = ClientFor(Guid.NewGuid(), AuthConstants.Roles.Admin);

        // Act
        Task<HttpResponseMessage>[] tasks = Enumerable.Range(0, ConcurrentRequests)
            .Select(index => client.SaveTranslatedTextAsync(id, $"Wersja {index}", pageTag))
            .ToArray();
        HttpResponseMessage[] responses = await Task.WhenAll(tasks);

        // Assert: every request names the same text, so one save wins (#1589).
        responses.ShouldAllBe(response => response.StatusCode == HttpStatusCode.OK
            || response.StatusCode == HttpStatusCode.Conflict
            || response.StatusCode == HttpStatusCode.PreconditionFailed);
        responses.Count(response => response.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        (await CountWaitingProposalsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task TheCopyColumnList_ShouldMatchTheTranslationsTableInTheModel()
    {
        // Arrange: a nullable column the COPY misses silently gets NULL, so the two must agree (spec 0014).
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        string[] modelColumns = [.. dbContext.Model.GetRelationalModel().Tables
            .Single(table => table.Name == "Translations")
            .Columns
            .Select(column => column.Name)
            .Where(name => name != "xmin")
            .Order()];

        // Act
        string columnList = BulkTranslationInserter.CopyCommand[
            (BulkTranslationInserter.CopyCommand.IndexOf('(') + 1)..BulkTranslationInserter.CopyCommand.IndexOf(')')];
        string[] copyColumns = [.. columnList.Split(',').Select(column => column.Trim().Trim('"')).Order()];

        // Assert
        copyColumns.ShouldBe(modelColumns);
    }

    [Fact]
    public void Model_TranslationsTable_ShouldMapNoProposalStampColumn()
    {
        // Arrange: no code reads or writes the two columns (#1497); a model that maps neither proves it.
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext writeContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        ApplicationReadDbContext readContext = scope.ServiceProvider.GetRequiredService<ApplicationReadDbContext>();

        // Act
        string?[] writeModelColumns = [.. writeContext.Model.FindEntityType(typeof(Translation))!
            .GetProperties()
            .Select(property => property.GetColumnName())];
        string?[] readModelColumns = [.. readContext.Model.FindEntityType(typeof(TranslationReadModel))!
            .GetProperties()
            .Select(property => property.GetColumnName())];

        // Assert
        writeModelColumns.ShouldNotContain(StampAtColumn);
        writeModelColumns.ShouldNotContain(StampNeedsReviewColumn);
        readModelColumns.ShouldNotContain(StampAtColumn);
        readModelColumns.ShouldNotContain(StampNeedsReviewColumn);
    }

    [Fact]
    public void Migrations_ProposalStampColumns_ShouldNotBeDropped()
    {
        // Arrange: the release before #1497 still maps them, so they stay until #1625 drops them (ADR-0023 §3).
        // The migrations are read, not the database, so the next release's N-1 run passes on its schema.
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        IMigrationsAssembly migrationsAssembly = dbContext.GetService<IMigrationsAssembly>();

        // Act
        MigrationOperation[] operations = [.. migrationsAssembly.Migrations.Values
            .SelectMany(migrationType => migrationsAssembly.CreateMigration(migrationType, dbContext.Database.ProviderName!).UpOperations)];
        string[] removedColumns = [.. operations.OfType<DropColumnOperation>()
            .Where(operation => operation.Table == "Translations")
            .Select(operation => operation.Name)
            .Concat(operations.OfType<RenameColumnOperation>()
                .Where(operation => operation.Table == "Translations")
                .Select(operation => operation.Name))];
        bool tableDropped = operations.OfType<DropTableOperation>().Any(operation => operation.Name == "Translations");
        string[] rawDrops = [.. operations.OfType<SqlOperation>()
            .Select(operation => operation.Sql)
            .Where(sql => sql.Contains("DROP COLUMN", StringComparison.OrdinalIgnoreCase)
                && (sql.Contains(StampAtColumn, StringComparison.Ordinal)
                    || sql.Contains(StampNeedsReviewColumn, StringComparison.Ordinal)))];

        // Assert
        removedColumns.ShouldNotContain(StampAtColumn);
        removedColumns.ShouldNotContain(StampNeedsReviewColumn);
        tableDropped.ShouldBeFalse();
        rawDrops.ShouldBeEmpty();
    }

    public TranslationProposalFlowTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Saves the bare row first, then runs <paramref name="steps"/> through the domain and saves again.</summary>
    private async Task<Translation> SeedAsync(long gossipId, Func<ApplicationWriteDbContext, Translation, Task> steps)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create($"English {gossipId}", null, null).Value,
            _versionId,
            Now).Value;

        await dbContext.SaveRowFirstAsync(row);
        await steps(dbContext, row);
        await dbContext.SaveChangesAsync();
        return row;
    }

    private async Task UpdateRowAsync(TranslationId id, Func<ApplicationWriteDbContext, Translation, Task> change)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        await change(dbContext, row);
    }

    private async Task<int> CountWaitingProposalsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.TranslationProposals.CountAsync(proposal =>
            proposal.Outcome == TranslationProposalOutcome.Waiting);
    }

    private async Task<TranslatorId> SeedTranslatorAsync(Guid subject, string displayName)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translator translator = Translator.Create(
            IdentityId.Create(subject), DisplayName.Create(displayName).Value, email: null, Now).Value;
        dbContext.Translators.Add(translator);
        await dbContext.SaveChangesAsync();
        return translator.Id;
    }

    private async Task<PaginationResponse<TranslationListItemResponse>> ListAsync(
        Guid subject,
        string role,
        ListTranslationsRequest request)
    {
        HttpResponseMessage response = await ClientFor(subject, role).GetAsync(
            QueryHelpers.AddQueryString(Route, request.ToQueryParameters()));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PaginationResponse<TranslationListItemResponse>>(JsonOptions))!;
    }

    private static async Task<T> GetHateoasAsync<T>(HttpClient client, string uri)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));
        HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    private static async Task<string?> ErrorCodeOfAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private HttpClient ClientFor(Guid subject, string role)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(role, AuthConstants.Scopes.Api, subject));
        return client;
    }
}

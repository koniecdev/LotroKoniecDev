using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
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
using LotroKoniecDev.TranslationSystem.Primitives.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

[Collection("TranslationApi")]
public sealed class SaveTranslatedTextTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string TranslationsRoute = "/api/v1/translations";
    private const string FileRoute = "/api/v1/translation-files/pl";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public SaveTranslatedTextTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now).Value;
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
    public async Task Save_OnUntranslatedRow_ShouldReturn200DraftAndStampSubmitter()
    {
        // Arrange
        await SeedAsync(gossipId: 1, source: "Welcome to Middle-earth!", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Witaj w Srodziemiu!");
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);

        // Assert: the submitter is the provisioned Translator with the token's display name.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldNotBeNull();
        body.Status.ShouldBe(TranslationStatus.Draft);
        body.TranslatedText.ShouldBe("Witaj w Srodziemiu!");
        body.Submitter.ShouldNotBeNull();
        body.Submitter.DisplayName.ShouldBe(TranslationSystemApiFactory.TestUserDisplayName);
    }

    [Fact]
    public async Task Save_OnARowACatalogEntryUses_ShouldReturnItsMemberships()
    {
        // Arrange: an empty list would say that no entry uses the row.
        await SeedAsync(gossipId: 1, source: "Welcome to Middle-earth!", SeedStatus.Untranslated);
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>().SeedCatalogEntryAsync(
                CatalogKind.Quest, 1879048439, "The Bird and Baby", [("Bestowal", null, FileId, 1)]);
        }

        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Witaj w Srodziemiu!");
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldNotBeNull().Memberships.Select(membership => (membership.Did, membership.Role))
            .ShouldBe([(1879048439, "Bestowal")]);
    }

    [Fact]
    public async Task Save_OnApprovedRow_ShouldKeepItApprovedAndLeaveTheFileUnchanged()
    {
        // Arrange: a save never changes what players get; only an approve does (spec 0014, Q1).
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Approved, polish: "Alfa");
        await SeedAsync(gossipId: 2, source: "Two", SeedStatus.Approved, polish: "Beta");
        await RebuildArtifactAsync();
        HttpResponseMessage before = await _factory.CreateClient().GetAsync(FileRoute);
        string fileBefore = await before.Content.ReadAsStringAsync();
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Alfa nowa");
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        // A rebuild after the save still builds the same file: the live text did not change.
        await RebuildArtifactAsync();
        HttpResponseMessage after = await _factory.CreateClient().GetAsync(FileRoute);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body!.Status.ShouldBe(TranslationStatus.Approved);
        body.TranslatedText.ShouldBe("Alfa");
        body.LiveProposal.ShouldNotBeNull().Text.ShouldBe("Alfa");
        body.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Alfa nowa");
        after.Headers.ETag.ShouldBe(before.Headers.ETag);
        (await after.Content.ReadAsStringAsync()).ShouldBe(fileBefore);
        fileBefore.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
    }

    [Fact]
    public async Task Save_OnApprovedRowWithTheSameText_ShouldKeepItApprovedAndAddAWaitingProposal()
    {
        // Arrange: every save is a proposal, an unchanged one included (owner decision of 2026-11-25).
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Approved, polish: "Alfa");
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Alfa");
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body!.Status.ShouldBe(TranslationStatus.Approved);
        body.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Alfa");
    }

    [Fact]
    public async Task Save_WhileAProposalWaits_ShouldReplaceIt()
    {
        // Arrange
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated, polish: null);
        using HttpClient client = TranslatorClient(Guid.NewGuid());
        TranslationDetailResponse first = (await (await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Pierwszy")).Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;

        // Act
        TranslationDetailResponse second = (await (await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Drugi")).Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;

        // Assert
        second.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Drugi");
        second.WaitingProposal.Id.ShouldNotBe(first.WaitingProposal!.Id);
        (await OutcomeOfAsync(first.WaitingProposal.Id)).ShouldBe(TranslationProposalOutcome.Replaced);
    }

    [Fact]
    public async Task Save_WithTrailingLineBreaksOnARowWhoseEnglishHasNone_ShouldStoreTheProposalWithoutThem()
    {
        // Arrange (#1476, spec 0014 "Trailing line breaks")
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated, polish: null);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        TranslationDetailResponse body = (await (await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Jeden\r\n\n")).Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;

        // Assert
        body.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Jeden");
    }

    [Fact]
    public async Task Save_OnARowWhoseStampDiffersFromItsLastChange_ShouldSave()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1, source: "One", SeedStatus.Approved, polish: "Alfa");
        await _factory.SetProposalStampAsync(id.Value, Now.AddHours(-5));
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Alfa nowa");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse body = (await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;
        body.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Alfa nowa");
        body.TranslatedText.ShouldBe("Alfa");
    }

    [Fact]
    public async Task Save_ForUnknownRowId_ShouldReturn404()
    {
        // Arrange: rows come only from import, so a save never creates one.
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            TranslatedTextSaving.RouteFor(TranslationId.Create()), new SaveTranslatedTextRequest("Polski"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Save_OnRemovedRow_ShouldReturn422()
    {
        // Arrange
        await SeedAsync(gossipId: 3, source: "Three", SeedStatus.ApprovedThenRemoved, polish: "Gamma");
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 3, "Gamma nowa");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Save_OnARowWithNothingToTranslate_ShouldReturn422AndSaveNothing()
    {
        // Arrange: a text of one space is the biggest group of such rows (#1421).
        TranslationId id = await SeedAsync(gossipId: 3, source: " ", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            TranslatedTextSaving.RouteFor(id), new SaveTranslatedTextRequest("Polski"));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("TranslationEntity.CannotEditNothingToTranslate");
        TranslationDetailResponse row = (await client.GetFromJsonAsync<TranslationDetailResponse>(
            $"/api/v1/translations/{id.Value}", JsonOptions))!;
        row.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        row.TranslatedText.ShouldBeNull();
        row.WaitingProposal.ShouldBeNull();
    }

    [Fact]
    public async Task Save_WithEmptyText_ShouldReturn400()
    {
        // Arrange
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "   ");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Save_WithOnlyLineBreaks_ShouldReturn400()
    {
        // Arrange
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "\r\n");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Save_WithEnterAtTheEnd_ShouldStoreTheTextWithoutTheLineBreak()
    {
        // Arrange: a textarea sends Enter as CR LF, and the English never ends with a break (#1476).
        TranslationId id = await SeedAsync(gossipId: 1, source: "Show all", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Pokaż wszystko\r\n");
        HttpResponseMessage readBack = await client.GetAsync($"{TranslationsRoute}/{id.Value}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse? saved = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        saved.ShouldNotBeNull().TranslatedText.ShouldBe("Pokaż wszystko");
        readBack.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse? stored = await readBack.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        stored.ShouldNotBeNull().TranslatedText.ShouldBe("Pokaż wszystko");
    }

    [Theory]
    [InlineData("Pokaż\0 wszystko")]
    [InlineData("Pokaż\u2028wszy\u0007stko")]
    public async Task Save_WithCharactersTheGameDoesNotUse_ShouldStoreTheTextWithoutThem(string typedText)
    {
        // Arrange: PostgreSQL refuses U+0000 in a text, so one that reached it would be a 500.
        TranslationId id = await SeedAsync(gossipId: 1, source: "Show all", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, typedText);
        HttpResponseMessage readBack = await client.GetAsync($"{TranslationsRoute}/{id.Value}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse? stored = await readBack.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        stored.ShouldNotBeNull().TranslatedText.ShouldBe("Pokaż wszystko");
    }

    [Fact]
    public async Task Save_WhenTheEnglishEndsWithALineBreak_ShouldKeepThePolishLineBreak()
    {
        // Arrange
        await SeedAsync(gossipId: 1, source: "Line one\n", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "Linia pierwsza\r\n");
        TranslationDetailResponse? saved = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        saved.ShouldNotBeNull().TranslatedText.ShouldBe("Linia pierwsza\r\n");
    }

    [Fact]
    public async Task Save_WithTextLongerThanTheDatAllows_ShouldReturn400()
    {
        // Arrange: the patcher could never write this row, so the API refuses it (#598).
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(
            _factory, FileId, 1, new string('ż', DatFormatConstants.MaxTranslatedTextLength + 1));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Save_WithTextExactlyAtTheDatLimit_ShouldPersistTheWholeText()
    {
        // Arrange: the CHECK constraint must accept the boundary too.
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());
        string atLimit = new('ż', DatFormatConstants.MaxTranslatedTextLength);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, atLimit);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        TranslationDetailResponse? detail = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        detail!.TranslatedText.ShouldBe(atLimit);
    }

    [Theory]
    [InlineData("Hail <--DO_NOT_TOUCH!-->!", "Witaj!")]
    [InlineData("Hail!", "Witaj <--DO_NOT_TOUCH!-->!")]
    public async Task Save_WithADifferentPlaceholderCountThanTheEnglish_ShouldReturn400AndLeaveNoTrace(
        string english, string polish)
    {
        // Arrange: a plain translator, so a permit would be spent if the refusal came late (#1437).
        await SeedAsync(gossipId: 1, source: english, SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.AsNoTracking().SingleAsync();
        row.TranslatedText.ShouldBeNull();
        row.Status.ShouldBe(TranslationStatus.Untranslated);
        row.UpdatedAt.ShouldBe(Now);
        (await dbContext.TranslationSaves.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Save_WithTheSamePlaceholderCountAsTheEnglish_ShouldReturn200AndStoreTheText()
    {
        // Arrange
        await SeedAsync(gossipId: 1, source: "Hail <--DO_NOT_TOUCH!-->!", SeedStatus.Untranslated);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(_factory, FileId, 1, "<--DO_NOT_TOUCH!--> wita!");
        TranslationDetailResponse? saved = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        saved.ShouldNotBeNull().TranslatedText.ShouldBe("<--DO_NOT_TOUCH!--> wita!");
    }

    [Fact]
    public async Task TranslatedTextCheckConstraint_ShouldRejectAnOverLongWriteThatBypassesTheApi()
    {
        // Arrange: the CHECK backstop (#598) sits below the validator and the domain guard, so only a
        // write past them reaches it. A dropped constraint would leave no other trace.
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        // Act
        Func<Task> write = () => dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE translation.\"Translations\" SET \"TranslatedText\" = repeat('a', {0});",
            DatFormatConstants.MaxTranslatedTextLength + 1);

        // Assert
        PostgresException violation = await write.ShouldThrowAsync<PostgresException>();
        violation.ConstraintName.ShouldBe("CK_Translations_TranslatedText_MaxLength");
    }

    [Fact]
    public async Task Save_WithoutToken_ShouldReturn401()
    {
        // Arrange
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);

        // Act
        HttpResponseMessage response = await _factory.CreateClient().SaveTranslatedTextAsync(_factory, FileId, 1, "Polski");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Save_ToTheAddressOfTheWholeList_ShouldReturn405AndSaveNothing()
    {
        // Arrange: the old save named its row in the body (#1588); the list's address now only reads.
        await SeedAsync(gossipId: 1, source: "One", SeedStatus.Untranslated);
        TranslationId id = await _factory.TranslationIdOfAsync(FileId, 1);
        using HttpClient client = TranslatorClient(Guid.NewGuid());

        // Act
        HttpResponseMessage response = await client.PutAsJsonAsync(
            TranslationsRoute, new { FileId, GossipId = 1, TranslatedText = "Polski" });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        HttpResponseMessage readBack = await client.GetAsync($"{TranslationsRoute}/{id.Value}");
        TranslationDetailResponse? row = await readBack.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        row.ShouldNotBeNull().TranslatedText.ShouldBeNull();
    }

    private async Task<TranslationProposalOutcome> OutcomeOfAsync(TranslationProposalId id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.TranslationProposals
            .Where(proposal => proposal.Id == id)
            .Select(proposal => proposal.Outcome)
            .SingleAsync();
    }

    private enum SeedStatus
    {
        Untranslated,
        Approved,
        ApprovedThenRemoved,
    }

    private async Task<TranslationId> SeedAsync(int gossipId, string source, SeedStatus status, string? polish = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            _versionId,
            Now).Value;

        switch (status)
        {
            case SeedStatus.Approved:
                await dbContext.SeedApprovedTextAsync(row, polish!, _seederId, _seederId, Now);
                break;
            case SeedStatus.ApprovedThenRemoved:
                await dbContext.SeedApprovedTextAsync(row, polish!, _seederId, _seederId, Now);
                row.MarkRemoved(_versionId, Now);
                break;
        }

        await dbContext.SaveRowFirstAsync(row);
        return row.Id;
    }

    private async Task RebuildArtifactAsync()
    {
        IPrecomputedTranslationFileProjector builder = _factory.Services.GetRequiredService<IPrecomputedTranslationFileProjector>();
        await builder.RebuildAsync("pl", CancellationToken.None);
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync();
        using JsonDocument document = await JsonDocument.ParseAsync(stream);
        return document.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private HttpClient TranslatorClient(Guid subject)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator, AuthConstants.Scopes.Api, subject));
        return client;
    }
}

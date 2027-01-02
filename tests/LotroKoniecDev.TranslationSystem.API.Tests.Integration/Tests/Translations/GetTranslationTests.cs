using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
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
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

[Collection("TranslationApi")]
public sealed class GetTranslationTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string SeederDisplayName = "Seed Author";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public GetTranslationTests(TranslationSystemApiFactory factory)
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
    public async Task Get_WithExistingId_ShouldReturn200AndPayload()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Witaj w Srodziemiu!");

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync($"/api/v1/translations/{id.Value}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        body.ShouldNotBeNull();
        body.Id.ShouldBe(id);
        body.FileId.ShouldBe(FileId);
        body.GossipId.ShouldBe(1001);
        body.SourceText.ShouldBe("Witaj w Srodziemiu!");
        body.Status.ShouldBe(TranslationStatus.Untranslated);
    }

    [Fact]
    public async Task Get_WithInvalidatedRow_ShouldExposePreviousSourceArgsAndTranslation()
    {
        // Arrange: an invalidated row. Distinct args values also catch a swapped ArgsOrder and ArgsId.
        TranslationId id = await SeedInvalidatedAsync();

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync($"/api/v1/translations/{id.Value}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        body.ShouldNotBeNull();
        body.Status.ShouldBe(TranslationStatus.NeedsReview);
        body.SourceText.ShouldBe("Reworded source");
        body.PreviousSourceText.ShouldBe("Original source");
        body.TranslatedText.ShouldBe("Polski tekst");
        body.ArgsOrder.ShouldBe("1-2");
        body.ArgsId.ShouldBe("3-4");
        body.Submitter.ShouldNotBeNull();
        body.Submitter.DisplayName.ShouldBe(SeederDisplayName);
    }

    [Fact]
    public async Task Get_WithUnknownId_ShouldReturn404()
    {
        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync($"/api/v1/translations/{Guid.NewGuid()}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_WithARowThatSeveralCatalogEntriesUse_ShouldListEveryUseInAFixedOrder()
    {
        // Arrange: seeded in almost the opposite of the expected order, and the last quest's slots turned around.
        // That quest has the lowest DID, so only the sort by name puts it last.
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Speak to the innkeeper");
        await SeedCatalogEntryAsync(
            CatalogKind.Quest, 1879048440, "The Bird and Baby", ("ObjectiveDialog", 2, 1001), ("Description", null, 1001));
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048442, "Mathoms", ("Objective", 7, 1001));
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048441, "Mathoms", ("Objective", 5, 1001));
        await SeedCatalogEntryAsync(CatalogKind.Deed, 1879048444, "Wolf Slayer", ("Name", null, 1002), ("LoreInfo", null, 1001));
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogTextSlots\" SET \"SortOrder\" = 100 - \"SortOrder\";");

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull();
        body.Memberships.Select(membership =>
                (membership.Kind, membership.Name, membership.Did, membership.Role, membership.ObjectiveIndex))
            .ShouldBe(
            [
                ("Deed", "Wolf Slayer", 1879048444, "LoreInfo", null),
                ("Quest", "Mathoms", 1879048441, "Objective", 5),
                ("Quest", "Mathoms", 1879048442, "Objective", 7),
                ("Quest", "The Bird and Baby", 1879048440, "Description", null),
                ("Quest", "The Bird and Baby", 1879048440, "ObjectiveDialog", 2)
            ]);
    }

    [Fact]
    public async Task Get_WithARowOneEntryUsesInManyPlaces_ShouldListThemInTheOrderOfItsTexts()
    {
        // Arrange: the stored order is turned around. Slots saved together lie in the table in a random order, so
        // with only two of them the right order comes out by chance in about half of the runs.
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Speak to the innkeeper");
        await SeedCatalogEntryAsync(
            CatalogKind.Quest,
            1879048441,
            "Mathoms",
            [.. Enumerable.Range(1, 8).Select(index => ("Objective", (int?)index, 1001L))]);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogTextSlots\" SET \"SortOrder\" = 100 - \"SortOrder\";");

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull();
        body.Memberships.Select(membership => membership.ObjectiveIndex).ShouldBe([8, 7, 6, 5, 4, 3, 2, 1]);
    }

    [Fact]
    public async Task Get_WithARowNoCatalogEntryUses_ShouldReturnAnEmptyList()
    {
        // Arrange: each text of these entries shares one half of the row's key, so a lookup by one half would find it.
        // The quest has no Name text, so nothing says that the row's file is its own.
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Witaj");
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048441, "Mathoms", ("Description", null, 1002));
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>().SeedCatalogEntryAsync(
                CatalogKind.Deed, 1879048442, "Wolf Slayer", [("Name", null, FileId + 1, 1001)]);
        }

        // Act: raw JSON, because the client's record turns a missing list into an empty one.
        string body = await TranslatorClient().GetStringAsync($"/api/v1/translations/{id.Value}");

        // Assert
        JsonNode memberships = JsonNode.Parse(body).ShouldNotBeNull()["memberships"].ShouldNotBeNull();
        memberships.AsArray().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(CatalogKind.Quest)]
    [InlineData(CatalogKind.Deed)]
    public async Task Get_WithARowOfAnEntrysOwnFileThatItDoesNotName_ShouldListItAsOtherWithALink(CatalogKind kind)
    {
        // Arrange (#1895)
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Collected the yellowed recipe");
        await SeedCatalogEntryAsync(kind, 1879048441, "Mathoms", ("Name", null, 1002));
        using HttpClient client = TranslatorClient();
        using HttpRequestMessage request = new(HttpMethod.Get, $"/api/v1/translations/{id.Value}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));

        // Act
        HttpResponseMessage response = await client.SendAsync(request);
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);

        // Assert
        CatalogEntryMembershipResponse membership = body.ShouldNotBeNull().Memberships.ShouldHaveSingleItem();
        (membership.Did, membership.Kind, membership.Name, membership.Role, membership.ObjectiveIndex)
            .ShouldBe((1879048441, kind.ToString(), "Mathoms", "Other", null));
        LinkDto link = membership.Links.ShouldHaveSingleItem();
        link.Rel.ShouldBe(Rels.CatalogEntry);
        new Uri(link.Href).AbsolutePath.ShouldBe($"/api/v1/catalog-entries/{kind}/1879048441");
    }

    [Fact]
    public async Task Get_WithARowThatTheEntryOfItsFileNames_ShouldListOnlyTheNamedUse()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Speak to the innkeeper");
        await SeedCatalogEntryAsync(
            CatalogKind.Quest, 1879048441, "Mathoms", ("Name", null, 1002), ("Objective", 1, 1001));

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull().Memberships.ShouldHaveSingleItem().Role.ShouldBe("Objective");
    }

    [Fact]
    public async Task Get_WithNamedAndOtherUses_ShouldSortThemTogether()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Speak to the innkeeper");
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048443, "Wolves", ("Name", null, 1004));
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048442, "Mathoms", ("Name", null, 1003), ("Objective", 1, 1001));
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048441, "Barrows", ("Name", null, 1002));

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull().Memberships.Select(membership => (membership.Name, membership.Role))
            .ShouldBe([("Barrows", "Other"), ("Mathoms", "Objective"), ("Wolves", "Other")]);
    }

    [Fact]
    public async Task Get_WithARemovedRowThatNoEntryNames_ShouldReturnAnEmptyList()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Witaj", removed: true);
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048441, "Mathoms", ("Name", null, 1002));

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull().Memberships.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_WithARowInTheFileOfAnotherKindsEntry_ShouldReturnAnEmptyList()
    {
        // Arrange: only quests and deeds show the texts of their file that nobody names.
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Witaj");
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048441, "Mathoms", ("Name", null, 1002));
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogEntries\" SET \"Kind\" = 'NewerKind';");

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull().Memberships.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_WithARemovedRow_ShouldStillListTheEntriesThatUseIt()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Witaj", removed: true);
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048441, "Mathoms", ("Name", null, 1001));

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull().Memberships.ShouldHaveSingleItem().Did.ShouldBe(1879048441);
    }

    [Fact]
    public async Task Get_WithTheNameOfItems_ShouldListEveryItemItNames()
    {
        // Arrange (#374): an item of the same file that has no name of its own is not among them.
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Cloth Leggings");
        await SeedCatalogEntryAsync(CatalogKind.Item, 1879048442, "Cloth Leggings", ("FoundName", null, 1001), ("description", null, 1002));
        await SeedCatalogEntryAsync(CatalogKind.Item, 1879048441, "Cloth Leggings", ("FoundName", null, 1001), ("description", null, 1002));
        await SeedCatalogEntryAsync(CatalogKind.Item, 1879048443, "Cloth Leggings", ("description", null, 1002));

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull().Memberships.Select(membership => (membership.Did, membership.Kind, membership.Role))
            .ShouldBe([(1879048441, "Item", "FoundName"), (1879048442, "Item", "FoundName")]);
    }

    [Fact]
    public async Task Get_WithARemovedRowThatWasTheNameOfAnItem_ShouldListOnlyTheEntriesThatNameIt()
    {
        // Arrange: the page of the first item shows no such text any more, so the editor must not lead there from it.
        // LOTRO Companion names the text for the other two entries, one of them an item too.
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Cloth Leggings", removed: true);
        await SeedCatalogEntryAsync(CatalogKind.Item, 1879048441, "Cloth Leggings", ("FoundName", null, 1001), ("description", null, 1002));
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048442, "Mathoms", ("Name", null, 1001));
        await SeedCatalogEntryAsync(CatalogKind.Item, 1879048443, "Cloth Trousers", ("pluralName", null, 1001));

        // Act
        TranslationDetailResponse? body =
            await TranslatorClient().GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{id.Value}", JsonOptions);

        // Assert
        body.ShouldNotBeNull().Memberships.Select(membership => (membership.Did, membership.Role))
            .ShouldBe([(1879048443, "pluralName"), (1879048442, "Name")]);
    }

    [Fact]
    public async Task Get_WithARowAnEntryUses_ShouldLinkToThatEntry()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Witaj");
        await SeedCatalogEntryAsync(CatalogKind.Quest, 1879048441, "Mathoms", ("Name", null, 1001));
        await SeedCatalogEntryAsync(CatalogKind.Deed, 1879048441, "Wolf Slayer", ("Name", null, 1001));
        using HttpClient client = TranslatorClient();
        using HttpRequestMessage request = new(HttpMethod.Get, $"/api/v1/translations/{id.Value}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));

        // Act
        HttpResponseMessage response = await client.SendAsync(request);
        TranslationDetailResponse? body = await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions);
        CatalogEntryMembershipResponse membership = body.ShouldNotBeNull().Memberships.Last();
        LinkDto link = membership.Links.ShouldHaveSingleItem();
        CatalogEntryDetailResponse? entry = await client.GetFromJsonAsync<CatalogEntryDetailResponse>(link.Href, JsonOptions);

        // Assert
        (link.Rel, link.Method).ShouldBe((Rels.CatalogEntry, "GET"));
        entry.ShouldNotBeNull();
        (entry.Kind, entry.Did, entry.Name).ShouldBe(("Quest", 1879048441, "Mathoms"));
    }

    [Fact]
    public async Task Get_WithoutToken_ShouldReturn401()
    {
        // Arrange
        TranslationId id = await SeedAsync(gossipId: 1001, source: "Witaj");

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync($"/api/v1/translations/{id.Value}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private HttpClient TranslatorClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator));
        return client;
    }

    private async Task SeedCatalogEntryAsync(
        CatalogKind kind,
        int did,
        string name,
        params (string Role, int? ObjectiveIndex, long GossipId)[] texts)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        await dbContext.SeedCatalogEntryAsync(
            kind, did, name, [.. texts.Select(text => (text.Role, text.ObjectiveIndex, FileId, text.GossipId))]);
    }

    private async Task<TranslationId> SeedAsync(int gossipId, string source, bool removed = false)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            _versionId,
            Now).Value;
        if (removed)
        {
            row.MarkRemoved(_versionId, Now);
        }

        dbContext.Translations.Add(row);
        await dbContext.SaveChangesAsync();
        return row.Id;
    }

    private async Task<TranslationId> SeedInvalidatedAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, 2002).Value,
            TranslationSource.Create("Original source", "1-2", "3-4").Value,
            _versionId,
            Now).Value;
        await dbContext.SeedProposalAsync(row, "Polski tekst", _seederId, Now);
        row.ApplySourceChange(TranslationSource.Create("Reworded source", "1-2", "3-4").Value, _versionId, Now);
        await dbContext.SaveRowFirstAsync(row);
        return row.Id;
    }
}

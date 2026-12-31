using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.CatalogEntries;

/// <summary>
/// The start page's answer over a real database. The rules of the groups, the levels and the order are in
/// <c>CatalogCategoryTreeTests</c>.
/// </summary>
[Collection("TranslationApi")]
public sealed class ListCatalogCategoriesTests : IAsyncLifetime
{
    private const string Route = "/api/v1/catalog-entries/categories";
    private const string ListRoute = "/api/v1/catalog-entries";
    private const int FirstDid = 1879048192;
    private const int FirstFileId = 620756992;
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;

    /// <summary>
    /// Moria has two parts and a deed, Great River has only a deed, and Angmar has no level. A quest with no
    /// category and a row with nothing to translate count nowhere.
    /// </summary>
    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion version = GameVersion.Create(LotroNotationVersion.Create("50.4").Value, Now, []).Value;
        Translator translator = Translator.Create(
            IdentityId.Create(Guid.NewGuid()), DisplayName.Create("Quentin Author").Value, email: null, Now).Value;
        dbContext.GameVersions.Add(version);
        dbContext.Translators.Add(translator);
        await dbContext.SaveChangesAsync();

        (CatalogKind Kind, string? Category, int? Level, TranslationStatus[] Texts)[] entries =
        [
            (CatalogKind.Quest, "Moria: The Great Delving", 50, [TranslationStatus.Approved, TranslationStatus.Draft]),
            (CatalogKind.Quest, "Moria: The Great Delving", 52, [TranslationStatus.Approved]),
            (CatalogKind.Quest, "Moria: Foundations of Stone", 60, [TranslationStatus.Untranslated, TranslationStatus.NothingToTranslate]),
            (CatalogKind.Deed, "Moria", 100, [TranslationStatus.NeedsReview]),
            (CatalogKind.Deed, "Great River", 75, [TranslationStatus.Approved]),
            (CatalogKind.Quest, "Angmar", -1, [TranslationStatus.Untranslated]),
            (CatalogKind.Quest, null, 10, [TranslationStatus.Approved]),
            (CatalogKind.Quest, "Epic - Vol. I, Book 10: The City of the Kings", null, [TranslationStatus.Draft]),
            (CatalogKind.Quest, "Epic - Vol. I, Book 9: The Shores of Evendim", null, [TranslationStatus.Draft])
        ];
        foreach ((int index, (CatalogKind kind, string? category, int? level, TranslationStatus[] texts)) in entries.Index())
        {
            foreach ((int gossipId, TranslationStatus status) in texts.Index())
            {
                await dbContext.SeedRowInStatusAsync(
                    FragmentKey.Create(FirstFileId + index, gossipId + 1).Value, status, version.Id, translator.Id, translator.Id, Now);
            }

            await dbContext.SeedCatalogEntryAsync(
                kind, FirstDid + index, $"Entry {index}", [("Name", null, FirstFileId + index, 1)], category, level);
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task List_TheWholeCatalog_ShouldGiveEveryGroupWithItsRowsLevelsAndProgress()
    {
        // Act
        IReadOnlyCollection<CatalogCategoryGroupResponse> groups = (await ListAsync()).Items;

        // Assert
        groups.Select(group => group.Group).ShouldBe([CatalogCategoryGroup.Zones, CatalogCategoryGroup.Story]);
        IReadOnlyList<CatalogCategoryRowResponse> zones = groups.First().Rows;
        zones.Select(zone => (zone.Name, zone.LevelRange, zone.LowestLevel, zone.HighestLevel)).ShouldBe(
        [
            ("Moria", CatalogLevelRange.UpTo65, 50, 60),
            ("Great River", CatalogLevelRange.UpTo95, 75, 75),
            ("Angmar", null, null, null)
        ]);
        zones[0].Kinds.ShouldBe(
        [
            new CatalogCategoryNumbersResponse("Quest", Category: null, Entries: 3, Approved: 2, TotalSlots: 4),
            new CatalogCategoryNumbersResponse("Deed", Category: null, Entries: 1, Approved: 0, TotalSlots: 1)
        ]);
        zones[0].Parts.Select(part => (part.Name, part.Kinds.Single())).ShouldBe(
        [
            ("The Great Delving", new CatalogCategoryNumbersResponse("Quest", "Moria: The Great Delving", 2, 2, 3)),
            ("Foundations of Stone", new CatalogCategoryNumbersResponse("Quest", "Moria: Foundations of Stone", 1, 0, 1)),
            ("Moria", new CatalogCategoryNumbersResponse("Deed", "Moria", 1, 0, 1))
        ]);
        zones[1].Kinds.ShouldBe([new CatalogCategoryNumbersResponse("Deed", Category: null, Entries: 1, Approved: 1, TotalSlots: 1)]);
        groups.Last().Rows.Select(row => row.Name)
            .ShouldBe(["Epic - Vol. I, Book 9: The Shores of Evendim", "Epic - Vol. I, Book 10: The City of the Kings"]);
    }

    [Fact]
    public async Task List_AZone_ShouldHaveTheSameNumbersAsItsList()
    {
        // Arrange
        CatalogCategoryNumbersResponse quests = (await ListAsync()).Items.First().Rows
            .Single(zone => zone.Name == "Moria").Kinds.Single(numbers => numbers.Kind == "Quest");

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = (await _factory.TranslatorClient()
            .GetFromJsonAsync<PaginationResponse<CatalogEntryListItemResponse>>($"{ListRoute}?zone=Moria", JsonOptions))
            .ShouldNotBeNull();

        // Assert
        (list.TotalCount, list.Items.Sum(item => item.Progress.Approved), list.Items.Sum(item => item.Progress.TotalSlots))
            .ShouldBe((quests.Entries, quests.Approved, quests.TotalSlots));
    }

    [Fact]
    public async Task List_AnEmptyCatalog_ShouldGiveNoGroup()
    {
        // Arrange
        await _factory.ResetDatabaseAsync("TRUNCATE translation.\"CatalogEntries\" CASCADE;");

        // Act
        CollectionResponse<CatalogCategoryGroupResponse> groups = await ListAsync();

        // Assert
        groups.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task List_AsHypermedia_ShouldCarryItsOwnAddress()
    {
        // Act
        CollectionResponse<CatalogCategoryGroupResponse> groups = await ListAsync();

        // Assert
        LinkDto self = groups.Links.ShouldHaveSingleItem();
        self.Rel.ShouldBe(Rels.Self);
        new Uri(self.Href).PathAndQuery.ShouldBe(Route);
    }

    [Theory]
    [InlineData("none", HttpStatusCode.Unauthorized)]
    [InlineData("service", HttpStatusCode.Forbidden)]
    [InlineData("translator", HttpStatusCode.OK)]
    public async Task List_AsAnyCaller_ShouldAnswerOnlySignedInPeople(string callerKind, HttpStatusCode expectedStatus)
    {
        // Arrange: a refused caller must not wake the database (#1955).
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = callerKind switch
        {
            "none" => null,
            "service" => new AuthenticationHeaderValue("Bearer", TranslationSystemApiFactory.CreateServiceAccessToken()),
            "translator" => new AuthenticationHeaderValue("Bearer", TranslationSystemApiFactory.CreateAccessToken()),
            _ => throw new ArgumentOutOfRangeException(nameof(callerKind), callerKind, null)
        };
        _factory.ReadContextSqlRecorder.Clear();
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(expectedStatus);
        _factory.ReadContextSqlRecorder.Commands.Concat(_factory.WriteContextSqlRecorder.Commands).Any()
            .ShouldBe(expectedStatus is HttpStatusCode.OK);
    }

    public ListCatalogCategoriesTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<CollectionResponse<CatalogCategoryGroupResponse>> ListAsync()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, Route);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));
        using HttpResponseMessage response = await _factory.TranslatorClient().SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<CollectionResponse<CatalogCategoryGroupResponse>>(JsonOptions)).ShouldNotBeNull();
    }
}

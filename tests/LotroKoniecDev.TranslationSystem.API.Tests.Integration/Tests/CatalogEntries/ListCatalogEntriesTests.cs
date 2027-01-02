using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.CatalogEntries;

[Collection("TranslationApi")]
public sealed class ListCatalogEntriesTests : IAsyncLifetime
{
    private const string Route = "/api/v1/catalog-entries";
    private const int FileId = 620756992;

    /// <summary>The DID of an entry is this number plus a small one, so a test can write the small one.</summary>
    private const int FirstDid = 1879048192;

    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _authorId;
    private TranslatorId _approverId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("50.4").Value, Now, []).Value;
        Translator author = NewTranslator("Quentin Author");
        Translator approver = NewTranslator("Rosalind Approver");
        dbContext.GameVersions.Add(gameVersion);
        dbContext.Translators.AddRange(author, approver);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _authorId = author.Id;
        _approverId = approver.Id;
    }

    public Task DisposeAsync()
    {
        _factory.ReadContextSqlRecorder.BeforeCommand = null;
        return Task.CompletedTask;
    }

    [Theory]
    [InlineData("Quest", 5, new[] { 18, 6, 3, 7, 2, 10 })]
    [InlineData("Deed", 1, new[] { 3, 1, 1, 0, 1, 0 })]
    [InlineData("Item", 3, new[] { 3, 1, 1, 0, 1, 1 })]
    public async Task List_EveryEntry_ShouldShowTheProgressOfItsOwnAddress(
        string kind,
        int expectedEntries,
        int[] expectedCountersOfTheFirst)
    {
        // Arrange: the counters exist twice, in SQL for the list and in C# for one entry. Each counter of quest 1 has
        // another number, so two swapped ones show. Quest 1 names most rows of its file, quest 2 only its name. The
        // names of items 2 and 3 have no live row: the first one never had any, and an import removed the other.
        long gossipId = 0;
        List<(string Role, int? ObjectiveIndex, int FileId, long GossipId)> named = [];
        foreach ((int index, TranslationStatus status) in
                 Enum.GetValues<TranslationStatus>().Where(status => status is not TranslationStatus.Unset).Index())
        {
            for (int row = 0; row <= 2 * index; row++)
            {
                await SeedRowAsync(++gossipId, status);
                named.Add((named.Count is 0 ? "Name" : "Objective", null, FileId, gossipId));
            }
        }

        await SeedRowAsync(++gossipId, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedRowAsync(++gossipId, TranslationStatus.Draft, removed: true);
        named.Add(("Objective", null, FileId, gossipId));
        const long neverSeen = 999;
        named.AddRange([.. Enumerable.Range(0, 9).Select(id => ("Objective", (int?)null, FileId, neverSeen + id))]);
        named.Add(named[0] with { Role = "Description" });
        await SeedRowAsync(1, TranslationStatus.Untranslated, fileId: FileId + 1);
        await SeedRowAsync(2, TranslationStatus.Approved, fileId: FileId + 1);
        await SeedRowAsync(1, TranslationStatus.NothingToTranslate, fileId: FileId + 2);

        await SeedEntryAsync(1, [.. named]);
        await SeedEntryAsync(2, [("Name", null, FileId, 1)]);
        await SeedEntryAsync(3, [("Description", null, FileId, 1)]);
        await SeedEntryAsync(4, [("Name", null, FileId + 2, 1)]);
        await SeedEntryAsync(5, [("Name", null, FileId + 3, 1)]);
        await SeedEntryAsync(1, [("Name", null, FileId + 1, 1), ("LoreInfo", 1, FileId, 2)], CatalogKind.Deed);
        await SeedEntryAsync(
            1,
            [("FoundName", null, FileId, 1), ("pluralName", null, FileId, 2), ("description", null, FileId, 5), ("label", null, FileId, neverSeen)],
            CatalogKind.Item);
        await SeedEntryAsync(2, [("FoundName", null, FileId + 3, 1), ("description", null, FileId, 5)], CatalogKind.Item);
        await SeedEntryAsync(3, [("FoundName", null, FileId, gossipId), ("description", null, FileId, neverSeen)], CatalogKind.Item);
        using HttpClient client = ClientAs("translator");

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync($"?kind={kind}");
        List<CatalogEntryDetailResponse> entries = [];
        foreach (CatalogEntryListItemResponse item in list.Items)
        {
            entries.Add((await client.GetFromJsonAsync<CatalogEntryDetailResponse>(
                $"{Route}/{item.Kind}/{item.Did}", JsonOptions)).ShouldNotBeNull());
        }

        // Assert
        list.Items.Count.ShouldBe(expectedEntries);
        list.Items.Select(item => (item.Did, item.Kind, item.Name, item.Category, item.Level, item.Progress))
            .ShouldBe(entries.Select(entry => (entry.Did, entry.Kind, entry.Name, entry.Category, entry.Level, entry.Progress)));
        CatalogEntryProgressResponse first = list.Items.First().Progress;
        new[] { first.TotalSlots, first.Approved, first.Draft, first.NeedsReview, first.Untranslated, first.MissingSlots }
            .ShouldBe(expectedCountersOfTheFirst);
    }

    [Theory]
    [InlineData("", new[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData("?progress=Untouched", new[] { 1 })]
    [InlineData("?progress=InProgress", new[] { 2, 3, 6 })]
    [InlineData("?progress=Complete", new[] { 4 })]
    [InlineData("?sort=progress", new[] { 1, 5, 6, 2, 3, 4 })]
    [InlineData("?sort=progress:desc", new[] { 4, 3, 2, 6, 1, 5 })]
    [InlineData("?sort=PROGRESS:desc&progress=InProgress", new[] { 3, 2, 6 })]
    [InlineData("?sort=name:desc&progress=InProgress", new[] { 6, 3, 2 })]
    public async Task List_WithAProgressFilterOrSort_ShouldCountEveryTextOfAnEntry(string options, int[] expectedDids)
    {
        // Arrange
        await SeedEntriesOfEveryProgressAsync();

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
        list.TotalCount.ShouldBe(expectedDids.Length);
    }

    [Theory]
    [InlineData("?sort=category,progress:desc", new[] { 2, 1, 5, 4, 3, 6 })]
    [InlineData("?sort=category:desc,progress", new[] { 3, 4, 5, 1, 2, 6 })]
    [InlineData("?sort=level:desc,PROGRESS,name:desc", new[] { 1, 3, 2, 4, 6, 5 })]
    [InlineData("?sort=nosuchkey,progress:desc&progress=Complete", new[] { 2, 5, 3, 6 })]
    public async Task List_WithTheProgressAfterAnotherKey_ShouldSortByItInsideEachGroup(string options, int[] expectedDids)
    {
        // Arrange: "Shire" and "shire" are two categories, and the last three entries have no real level.
        (int Did, string Name, string? Category, int? Level, TranslationStatus Status)[] entries =
        [
            (1, "Alpha", "Bree-land", 5, TranslationStatus.Draft), (2, "Alpha", "Bree-land", 5, TranslationStatus.Approved),
            (3, "Bravo", "shire", 5, TranslationStatus.Approved), (4, "Alpha", "Shire", -1, TranslationStatus.Untranslated),
            (5, "Alpha", "Shire", null, TranslationStatus.Approved), (6, "Bravo", null, -2, TranslationStatus.Approved)
        ];
        foreach ((int did, string name, string? category, int? level, TranslationStatus status) in entries)
        {
            await SeedRowAsync(1, status, fileId: FileId + did);
            await SeedEntryAsync(did, [("Name", null, FileId + did, 1)], name: name, category: category, level: level);
        }

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("?sort=progress", new[] { 2, 1 })]
    [InlineData("?sort=progress:desc", new[] { 1, 2 })]
    [InlineData("?progress=Complete", new[] { 1 })]
    [InlineData("?progress=Untouched", new int[0])]
    public async Task List_WithAnEntryNobodyCountedYet_ShouldTreatItAsOneWithNoTextToTranslate(string options, int[] expectedDids)
    {
        // Arrange: quest 2 stands for one that an import has just added, before the worker counted it. Both are complete.
        await SeedRowAsync(1, TranslationStatus.Approved, fileId: FileId + 1);
        await SeedEntryAsync(1, [("Name", null, FileId + 1, 1)]);
        await ListAsync("?sort=progress");
        await SeedRowAsync(1, TranslationStatus.Approved, fileId: FileId + 2);
        await SeedEntryAsync(2, [("Name", null, FileId + 2, 1)]);

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("?kind=Quest&progress=Untouched", new[] { 1 })]
    [InlineData("?kind=deed&progress=Complete", new[] { 1 })]
    [InlineData("?kind=deed&progress=Untouched", new int[0])]
    public async Task List_WithAQuestAndADeedOfOneDid_ShouldFilterEachByItsOwnProgress(string options, int[] expectedDids)
    {
        // Arrange: a DID is unique only inside one kind (ADR-0086).
        await SeedRowAsync(1, TranslationStatus.Untranslated, fileId: FileId + 1);
        await SeedRowAsync(1, TranslationStatus.Approved, fileId: FileId + 2);
        await SeedEntryAsync(1, [("Name", null, FileId + 1, 1)]);
        await SeedEntryAsync(1, [("Name", null, FileId + 2, 1)], CatalogKind.Deed);

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("progress=")]
    [InlineData("progress=Nope")]
    [InlineData("progress=untouched")]
    public async Task List_WithAProgressThatDoesNotBind_ShouldReturn400(string option)
    {
        // Act
        HttpResponseMessage response = await ClientAs("translator").GetAsync($"{Route}?{option}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("progress=0")]
    [InlineData("progress=7")]
    [InlineData("progress=-1")]
    [InlineData("progress=Untouched,InProgress")]
    [InlineData("progress=Untouched,Complete")]
    [InlineData("progress=InProgress,Complete")]
    [InlineData("progress=Untouched,InProgress,Complete")]
    [InlineData("progress=Complete&progress=Untouched")]
    public async Task List_WithAProgressThatIsNoSingleFilter_ShouldReturn400WithItsCode(string option)
    {
        // Act: binding joins a comma list with OR, and two filters must not turn into a third one.
        HttpResponseMessage response = await ClientAs("translator").GetAsync($"{Route}?{option}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonNode problem = JsonNode.Parse(await response.Content.ReadAsStringAsync()).ShouldNotBeNull();
        problem["errorCode"].ShouldNotBeNull().GetValue<string>().ShouldBe("CatalogEntries.UnknownProgress");
    }

    [Theory]
    [InlineData("", new[] { 1, 2 })]
    [InlineData("?kind=", new[] { 1, 2 })]
    [InlineData("?kind=%20%00", new[] { 1, 2 })]
    [InlineData("?kind=quest", new[] { 1, 2 })]
    [InlineData("?kind=QUEST%00", new[] { 1, 2 })]
    [InlineData("?kind=deed", new[] { 1, 3 })]
    [InlineData("?kind=newerkind", new[] { 4 })]
    [InlineData("?kind=NoSuchKind", new int[0])]
    [InlineData("?kind=NoSuchKind&progress=Untouched", new int[0])]
    public async Task List_WithAKind_ShouldShowTheEntriesOfThatKindOnly(string options, int[] expectedDids)
    {
        // Arrange: after a rollback, rows of a kind this release does not know are still there (ADR-0086 §7).
        await SeedEntryAsync(1);
        await SeedEntryAsync(2);
        await SeedEntryAsync(1, kind: CatalogKind.Deed);
        await SeedEntryAsync(3, kind: CatalogKind.Deed);
        await SeedEntryAsync(4, kind: CatalogKind.Deed);
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"CatalogEntries\" SET \"Kind\" = 'NewerKind' WHERE \"Did\" = {FirstDid + 4};");

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
        list.TotalCount.ShouldBe(expectedDids.Length);
    }

    [Fact]
    public async Task List_KindInAnotherLetterCase_ShouldShowTheStoredKind()
    {
        // Arrange
        await SeedEntryAsync(1);

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync("?kind=qUeSt");

        // Assert
        list.Items.ShouldHaveSingleItem().Kind.ShouldBe("Quest");
    }

    [Theory]
    [InlineData("?category=Shire", new[] { 1, 2 })]
    [InlineData("?category=The%20Lone-lands", new[] { 3 })]
    [InlineData("?category=%20The%20%0A%20Lone-lands%00", new[] { 3 })]
    [InlineData("?category=", new[] { 4, 1, 2, 3 })]
    [InlineData("?category=%00", new[] { 4, 1, 2, 3 })]
    [InlineData("?category=Lone", new int[0])]
    [InlineData("?category=Shire&progress=Untouched", new int[0])]
    [InlineData("?search=BIRD", new[] { 1 })]
    [InlineData("?search=bird%00%20%20and", new[] { 1 })]
    [InlineData("?search=%20%00", new[] { 4, 1, 2, 3 })]
    [InlineData("?search=100%25", new[] { 2 })]
    [InlineData("?search=_", new[] { 3 })]
    [InlineData("?search=%5C", new int[0])]
    [InlineData("?search=Shire", new int[0])]
    [InlineData("?category=Shire&search=proof", new[] { 2 })]
    [InlineData("?category=Shire&search=bird&sort=progress", new[] { 1 })]
    public async Task List_WithACategoryOrASearch_ShouldKeepTheEntriesThatMatchBoth(string options, int[] expectedDids)
    {
        // Arrange: no text of any entry has a row, so all of them have no text to translate.
        await SeedEntryAsync(1, name: "The Bird and Baby", category: "Shire");
        await SeedEntryAsync(2, name: "The proof is 100% real", category: "Shire");
        await SeedEntryAsync(3, name: "Under_score", category: "The Lone-lands");
        await SeedEntryAsync(4, name: "Another proof", category: "Bree-land");

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
        list.TotalCount.ShouldBe(expectedDids.Length);
    }

    [Theory]
    [InlineData("?zone=Moria", new[] { 2, 1 })]
    [InlineData("?zone=%20the%20M%C3%B3RIA%00", new[] { 2, 1 })]
    [InlineData("?zone=", new[] { 2, 1, 3, 4 })]
    [InlineData("?zone=%00", new[] { 2, 1, 3, 4 })]
    [InlineData("?zone=The%20Great%20Delving", new int[0])]
    [InlineData("?zone=NoSuchZone", new int[0])]
    [InlineData("?zone=%EF%BF%BE", new int[0])]
    [InlineData("?zone=%F0%9F", new int[0])]
    [InlineData("?zone=Moria&category=Moria", new[] { 2 })]
    [InlineData("?zone=Moria&category=Shire", new int[0])]
    [InlineData("?zone=Moria&search=halls", new[] { 1 })]
    [InlineData("?zone=Moria&sort=progress,name:desc", new[] { 1, 2 })]
    [InlineData("?zone=Moria&progress=Untouched", new int[0])]
    [InlineData("?kind=Deed&zone=Moria", new[] { 5, 6 })]
    [InlineData("?kind=Deed&zone=Shire", new int[0])]
    public async Task List_WithAZone_ShouldShowTheEntriesOfAllItsCategories(string options, int[] expectedDids)
    {
        // Arrange: only the names of the quests say where the second deed belongs.
        await SeedEntryAsync(1, name: "The Halls", category: "Moria: The Great Delving");
        await SeedEntryAsync(2, name: "The Gate", category: "Moria");
        await SeedEntryAsync(3, name: "The Bird and Baby", category: "Shire");
        await SeedEntryAsync(4, name: "A quest with no category");
        await SeedEntryAsync(5, kind: CatalogKind.Deed, category: "Moria");
        await SeedEntryAsync(6, kind: CatalogKind.Deed, category: "The Great Delving");

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
        list.TotalCount.ShouldBe(expectedDids.Length);
    }

    [Theory]
    [InlineData("", new[] { 5, 4, 3, 2, 1, 6 })]
    [InlineData("?sort=category", new[] { 5, 4, 3, 2, 1, 6 })]
    [InlineData("?sort=category:desc", new[] { 6, 5, 4, 3, 2, 1 })]
    [InlineData("?sort=NAME", new[] { 5, 4, 3, 1, 6, 2 })]
    [InlineData("?sort=name:desc", new[] { 2, 1, 6, 3, 4, 5 })]
    [InlineData("?sort=level", new[] { 5, 6, 4, 3, 2, 1 })]
    [InlineData("?sort=level:desc,name", new[] { 1, 2, 4, 3, 6, 5 })]
    [InlineData("?sort=nosuchkey:desc", new[] { 6, 5, 4, 3, 2, 1 })]
    [InlineData("?sort=,", new[] { 5, 4, 3, 2, 1, 6 })]
    public async Task List_WithASort_ShouldPutItsKeysBeforeTheDefaultOnes(string options, int[] expectedDids)
    {
        // Arrange: 3 and 4 share a level, and 1 and 6 share a name, so the default keys decide between them.
        await SeedEntryAsync(1, name: "Delta", category: "Bree-land", level: 40);
        await SeedEntryAsync(2, name: "Echo", category: "Bree-land", level: 30);
        await SeedEntryAsync(4, name: "Bravo", category: "Bree-land", level: 20);
        await SeedEntryAsync(3, name: "Charlie", category: "Bree-land", level: 20);
        await SeedEntryAsync(5, name: "Alpha", category: "Bree-land", level: 10);
        await SeedEntryAsync(6, name: "Delta", category: "Shire", level: 15);

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?sort=progress")]
    public async Task List_EntriesThatDifferOnlyByTheirDid_ShouldOrderThemByIt(string options)
    {
        // Arrange
        foreach (int did in new[] { 3, 1, 2 })
        {
            await SeedEntryAsync(did, category: "Shire", level: 5);
        }

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe([1, 2, 3]);
    }

    [Theory]
    [InlineData("", new[] { 1, 2, 3, 4 })]
    [InlineData("?sort=category", new[] { 1, 2, 3, 4 })]
    [InlineData("?sort=category:desc", new[] { 2, 1, 3, 4 })]
    [InlineData("?sort=category:desc,progress", new[] { 2, 1, 3, 4 })]
    public async Task List_EntriesWithNoCategory_ShouldComeAfterEveryCategory(string options, int[] expectedDids)
    {
        // Arrange
        await SeedEntryAsync(4, name: "Delta");
        await SeedEntryAsync(2, name: "Bravo", category: "Shire");
        await SeedEntryAsync(3, name: "Alpha");
        await SeedEntryAsync(1, name: "Charlie", category: "Bree-land");

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
    }

    [Theory]
    [InlineData("", new[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData("?sort=level", new[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData("?sort=level:desc", new[] { 2, 1, 3, 4, 5, 6 })]
    [InlineData("?sort=level:desc&progress=Untouched", new[] { 2, 1, 3, 4, 5, 6 })]
    public async Task List_LevelCodesAndMissingLevels_ShouldComeAsOneGroupAfterTheRealLevels(string options, int[] expectedDids)
    {
        // Arrange: -1 and -2 are codes, not levels (spec 0008). The names mix the three kinds of "no level".
        (int Did, string Name, int? Level)[] entries =
        [
            (6, "Foxtrot", -1), (3, "Charlie", -2), (5, "Echo", -1), (2, "Bravo", 150), (4, "Delta", null), (1, "Zulu", 0)
        ];
        foreach ((int did, string name, int? level) in entries)
        {
            await SeedRowAsync(did, TranslationStatus.Untranslated, fileId: FileId + did);
            await SeedEntryAsync(did, [("Name", null, FileId + did, did)], name: name, category: "Shire", level: level);
        }

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        DidsOf(list).ShouldBe(expectedDids);
        list.Items.Select(item => item.Level).ShouldBe(
            expectedDids.Select(did => entries.Single(entry => entry.Did == did).Level));
    }

    [Theory]
    [InlineData("")]
    [InlineData("&sort=progress")]
    public async Task List_PageByPage_ShouldShowEveryEntryOnceWithTheSameTotal(string option)
    {
        // Arrange
        for (int did = 1; did <= 5; did++)
        {
            await SeedEntryAsync(did);
        }

        // Act
        PaginationResponse<CatalogEntryListItemResponse> first = await ListAsync($"?pageSize=2&page=1{option}");
        PaginationResponse<CatalogEntryListItemResponse> second = await ListAsync($"?pageSize=2&page=2{option}");
        PaginationResponse<CatalogEntryListItemResponse> third = await ListAsync($"?pageSize=2&page=3{option}");
        PaginationResponse<CatalogEntryListItemResponse> fourth = await ListAsync($"?pageSize=2&page=4{option}");

        // Assert
        new[] { DidsOf(first), DidsOf(second), DidsOf(third), DidsOf(fourth) }
            .ShouldBe(new int[][] { [1, 2], [3, 4], [5], [] });
        new[] { first.TotalCount, second.TotalCount, third.TotalCount, fourth.TotalCount }.ShouldAllBe(count => count == 5);
        (third.Page, third.PageSize, third.TotalPages).ShouldBe((3, 2, 3));
    }

    [Theory]
    [InlineData("?page=2147483647&pageSize=100")]
    [InlineData("?page=2147483647&pageSize=100&sort=progress")]
    public async Task List_AHugePageNumber_ShouldReturnAnEmptyPage(string options)
    {
        // Arrange
        await SeedEntryAsync(1);

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        list.Items.ShouldBeEmpty();
        list.TotalCount.ShouldBe(1);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("", 4)]
    [InlineData("?sort=name:desc", 4)]
    [InlineData("?sort=level&category=Shire&search=bird", 4)]
    public async Task List_WithNoProgressFilterOrSort_ShouldCountOnlyTheTextsOfThePage(string options, int entryCount)
    {
        // Arrange
        await SeedEntriesInTheShireAsync(entryCount);
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert: the kind, the total, the page and the counters of the page, for any number of entries.
        list.Items.Count.ShouldBe(entryCount);
        IReadOnlyList<string> statements = _factory.ReadContextSqlRecorder.Commands;
        statements.Select(CountsTexts).ShouldBe([false, false, false, true]);
    }

    [Fact]
    public async Task List_OnePageOfALongerList_ShouldCountTheTextsOfItsOwnEntriesOnly()
    {
        // Arrange: only the SQL shows it. The answer stays the same when every page counts all texts of the kind.
        await SeedEntriesInTheShireAsync(4);
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync("?pageSize=1");

        // Assert: the named texts and the other texts are two parts of one count, and each needs its own limit.
        DidsOf(list).ShouldBe([1]);
        string counters = _factory.ReadContextSqlRecorder.Commands.Single(CountsTexts);
        string[] parts = counters[..counters.IndexOf("GROUP BY", StringComparison.Ordinal)].Split("UNION ALL");
        parts.Select(part => part.Contains("\"Did\" = ANY (")).ShouldBe([true, true]);
    }

    [Theory]
    [InlineData("?progress=Untouched", 1)]
    [InlineData("?progress=Untouched", 4)]
    [InlineData("?sort=progress", 4)]
    [InlineData("?sort=category,PROGRESS:desc", 4)]
    public async Task List_WithAProgressFilterOrSort_ShouldCountTheWholeCatalogOnlyForTheFirstRequest(
        string options,
        int entryCount)
    {
        // Arrange
        await SeedEntriesInTheShireAsync(entryCount);
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        PaginationResponse<CatalogEntryListItemResponse> first = await ListAsync(options);
        IReadOnlyList<string> firstStatements = _factory.ReadContextSqlRecorder.Commands;
        _factory.ReadContextSqlRecorder.Clear();
        PaginationResponse<CatalogEntryListItemResponse> second = await ListAsync(options);
        IReadOnlyList<string> secondStatements = _factory.ReadContextSqlRecorder.Commands;

        // Assert: the kind, the whole catalog, the list and the counters of the page, for any number of entries.
        first.Items.Count.ShouldBe(entryCount);
        DidsOf(second).ShouldBe(DidsOf(first));
        firstStatements.Select(CountsTexts).ShouldBe([false, true, false, true]);
        secondStatements.Select(CountsTexts).ShouldBe([false, false, true]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?sort=progress")]
    public async Task List_WhenAnImportLandsBeforeTheCounters_ShouldStillShowTheEntries(string options)
    {
        // Arrange: an import gives every entry a new id (ADR-0086 §3), and this one also leaves an entry out.
        await SeedEntryAsync(1);
        await SeedEntryAsync(2);
        await SeedEntryAsync(3);
        // The progress is held before the import, so the counters of the page are the only count left.
        await ListAsync("?sort=progress");
        bool replaced = false;
        _factory.ReadContextSqlRecorder.BeforeCommand = command =>
        {
            if (!replaced && CountsTexts(command))
            {
                replaced = true;
                _factory.ExecuteSqlAsync("DELETE FROM translation.\"CatalogEntries\";").GetAwaiter().GetResult();
                SeedEntryAsync(3).GetAwaiter().GetResult();
                SeedEntryAsync(1).GetAwaiter().GetResult();
            }
        };

        // Act
        PaginationResponse<CatalogEntryListItemResponse> list = await ListAsync(options);

        // Assert
        replaced.ShouldBeTrue();
        DidsOf(list).ShouldBe([1, 3]);
    }

    [Theory]
    [InlineData("none", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    [InlineData("service", HttpStatusCode.Forbidden)]
    [InlineData("unknown-role", HttpStatusCode.Forbidden)]
    [InlineData("translator", HttpStatusCode.OK)]
    [InlineData("reviewer", HttpStatusCode.OK)]
    [InlineData("admin", HttpStatusCode.OK)]
    public async Task List_AsAnyCaller_ShouldAnswerOnlySignedInPeople(string callerKind, HttpStatusCode expectedStatus)
    {
        // Arrange: a refused caller must not wake the database (#1955).
        await SeedEntryAsync(1);
        _factory.ReadContextSqlRecorder.Clear();
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        HttpResponseMessage response = await ClientAs(callerKind).GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(expectedStatus);
        _factory.ReadContextSqlRecorder.Commands.Concat(_factory.WriteContextSqlRecorder.Commands).Any()
            .ShouldBe(expectedStatus is HttpStatusCode.OK);
    }

    [Fact]
    public async Task List_AsHypermedia_ShouldLinkEachEntryAndKeepTheOptionsInThePageLinks()
    {
        // Arrange
        CatalogEntry entry = await SeedEntryAsync(1, name: "The Bird and Baby", category: "Shire");
        await SeedEntryAsync(2, name: "The Bird and Baby", category: "Shire");

        // Act
        JsonNode list = await GetHateoasJsonAsync(
            "?kind=quest&category=Shire&search=bird&progress=Untouched&sort=name:desc&pageSize=1");
        JsonNode unfiltered = await GetHateoasJsonAsync("?kind=quest&category=Shire&zone=Shire&search=bird&sort=name:desc&pageSize=1");

        // Assert
        list["links"].ShouldNotBeNull().AsArray().Select(link => link.ShouldNotBeNull()["rel"]!.GetValue<string>())
            .ShouldBe([Rels.Self]);
        JsonNode next = unfiltered["links"].ShouldNotBeNull().AsArray()
            .Single(link => link!["rel"]!.GetValue<string>() == Rels.NextPage).ShouldNotBeNull();
        new Uri(next["href"]!.GetValue<string>()).PathAndQuery
            .ShouldBe($"{Route}?kind=quest&category=Shire&zone=Shire&search=bird&sort=name%3Adesc&page=2&pageSize=1");
        JsonNode item = unfiltered["items"].ShouldNotBeNull().AsArray().ShouldHaveSingleItem().ShouldNotBeNull();
        JsonNode self = item["links"].ShouldNotBeNull().AsArray().ShouldHaveSingleItem().ShouldNotBeNull();
        new Uri(self["href"]!.GetValue<string>()).AbsolutePath.ShouldBe($"{Route}/Quest/{FirstDid + 1}");
        unfiltered.ToJsonString().ShouldNotContain(entry.Id.Value.ToString(), Case.Insensitive);
    }

    public ListCatalogEntriesTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Translator NewTranslator(string displayName) =>
        Translator.Create(IdentityId.Create(Guid.NewGuid()), DisplayName.Create(displayName).Value, email: null, Now).Value;

    private static int[] DidsOf(PaginationResponse<CatalogEntryListItemResponse> list) =>
        [.. list.Items.Select(item => item.Did - FirstDid)];

    private static bool CountsTexts(string statement) => statement.Contains("GROUP BY");

    private HttpClient ClientAs(string callerKind)
    {
        string? token = callerKind switch
        {
            "none" => null,
            "expired" => TranslationSystemApiFactory.CreateExpiredAccessToken(),
            "service" => TranslationSystemApiFactory.CreateServiceAccessToken(),
            "translator" => TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator),
            "admin" => TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin),
            "reviewer" => TranslationSystemApiFactory.CreateAccessTokenWithRoles(
                Guid.NewGuid(), AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer),
            "unknown-role" => TranslationSystemApiFactory.CreateAccessToken("NotARole"),
            _ => throw new ArgumentOutOfRangeException(nameof(callerKind), callerKind, null)
        };

        HttpClient client = _factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private async Task<PaginationResponse<CatalogEntryListItemResponse>> ListAsync(string options)
    {
        using HttpClient client = ClientAs("translator");
        using HttpResponseMessage response = await client.GetAsync($"{Route}{options}");
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);

        return JsonSerializer.Deserialize<PaginationResponse<CatalogEntryListItemResponse>>(body, JsonOptions).ShouldNotBeNull();
    }

    private async Task<JsonNode> GetHateoasJsonAsync(string options)
    {
        using HttpClient client = ClientAs("translator");
        using HttpRequestMessage request = new(HttpMethod.Get, $"{Route}{options}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));

        using HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return JsonNode.Parse(await response.Content.ReadAsStringAsync()).ShouldNotBeNull();
    }

    /// <summary>
    /// Approved / total: 1 is 0/2, 2 is 1/2, 3 is 3/4, 4 is 1/1 with a missing text, 5 is 0/0, and 6 is 1/3, where
    /// it names only the approved text.
    /// </summary>
    private async Task SeedEntriesOfEveryProgressAsync()
    {
        (int Did, TranslationStatus[] Rows, int NamedTexts)[] entries =
        [
            (1, [TranslationStatus.Draft, TranslationStatus.NeedsReview], 2),
            (2, [TranslationStatus.Approved, TranslationStatus.Untranslated], 2),
            (3, [TranslationStatus.Approved, TranslationStatus.Approved, TranslationStatus.Approved, TranslationStatus.Draft], 4),
            (4, [TranslationStatus.Approved, TranslationStatus.NothingToTranslate], 3),
            (5, [TranslationStatus.NothingToTranslate], 1),
            (6, [TranslationStatus.Approved, TranslationStatus.Untranslated, TranslationStatus.Draft], 1)
        ];

        foreach ((int did, TranslationStatus[] rows, int namedTexts) in entries)
        {
            foreach ((int index, TranslationStatus status) in rows.Index())
            {
                await SeedRowAsync(index + 1, status, fileId: FileId + did);
            }

            await SeedEntryAsync(
                did,
                [.. Enumerable.Range(1, namedTexts)
                    .Select(gossipId => (gossipId is 1 ? "Name" : "Objective", (int?)null, FileId + did, (long)gossipId))],
                name: $"Quest {did}");
        }
    }

    private async Task SeedEntriesInTheShireAsync(int count)
    {
        for (int did = 1; did <= count; did++)
        {
            await SeedRowAsync(1, TranslationStatus.Untranslated, fileId: FileId + did);
            await SeedRowAsync(2, TranslationStatus.Untranslated, fileId: FileId + did);
            await SeedEntryAsync(did, [("Name", null, FileId + did, 1)], category: "Shire");
        }
    }

    /// <summary>An entry whose only text has no row.</summary>
    private Task<CatalogEntry> SeedEntryAsync(
        int did,
        string name = "The Bird and Baby",
        string? category = null,
        int? level = null,
        CatalogKind kind = CatalogKind.Quest) =>
        SeedEntryAsync(did, [("Name", null, FileId, 1)], kind, name, category, level);

    private async Task<CatalogEntry> SeedEntryAsync(
        int did,
        (string Role, int? ObjectiveIndex, int FileId, long GossipId)[] texts,
        CatalogKind kind = CatalogKind.Quest,
        string name = "The Bird and Baby",
        string? category = null,
        int? level = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.SeedCatalogEntryAsync(kind, FirstDid + did, name, texts, category, level);
    }

    private async Task SeedRowAsync(
        long gossipId,
        TranslationStatus status,
        string? waitingCorrection = null,
        bool removed = false,
        int fileId = FileId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        await dbContext.SeedRowInStatusAsync(
            FragmentKey.Create(fileId, gossipId).Value,
            status,
            _versionId,
            _authorId,
            _approverId,
            Now,
            waitingCorrection,
            removed);
    }
}

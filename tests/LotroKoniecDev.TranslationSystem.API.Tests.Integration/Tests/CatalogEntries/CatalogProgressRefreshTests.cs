using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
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
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.CatalogEntries;

/// <summary>
/// Which writes reach the held progress of the catalog (#1968). Every test asks the filter first, so the numbers are
/// held before the write and a write that asks for no new count leaves the old answer.
/// </summary>
[Collection("TranslationApi")]
public sealed class CatalogProgressRefreshTests : IAsyncLifetime
{
    private const string Route = "/api/v1/catalog-entries";
    private const int FileId = 620756992;
    private const int QuestDid = 1879048193;
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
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

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task List_AfterAnApproval_ShouldFilterByTheNewProgressOnceTheCountEnded()
    {
        // Arrange
        Translation[] rows = await SeedQuestAsync(TranslationStatus.Draft, TranslationStatus.Draft);
        CatalogEntryProgressFilter[] before = await FiltersThatShowAsync(QuestDid);

        // Act
        HttpResponseMessage response = await AdminClient().PostAsJsonAsync(
            $"/api/v1/translations/{rows[0].Id.Value}/approve",
            new ApproveTranslationRequest(rows[0].WaitingProposal!.Id.Value, rows[0].UpdatedAt));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe([CatalogEntryProgressFilter.Untouched]);
        (await FiltersThatShowAsync(QuestDid)).ShouldBe([CatalogEntryProgressFilter.InProgress]);
    }

    [Fact]
    public async Task List_AfterABulkApproval_ShouldFilterByTheNewProgressOnceTheCountEnded()
    {
        // Arrange
        Translation[] rows = await SeedQuestAsync(TranslationStatus.Draft, TranslationStatus.Draft);
        CatalogEntryProgressFilter[] before = await FiltersThatShowAsync(QuestDid);

        // Act
        HttpResponseMessage response = await AdminClient().PostAsJsonAsync(
            "/api/v1/translations/approve",
            new BulkApproveTranslationsRequest([.. rows.Select(row =>
                new BulkApproveTranslationItem(row.Id.Value, row.WaitingProposal!.Id.Value, row.UpdatedAt))]));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe([CatalogEntryProgressFilter.Untouched]);
        (await FiltersThatShowAsync(QuestDid)).ShouldBe([CatalogEntryProgressFilter.Complete]);
    }

    [Fact]
    public async Task List_AfterTheApprovalOfANameThatTwoItemsShare_ShouldCallBothComplete()
    {
        // Arrange (#374)
        const int otherDid = QuestDid + 1;
        Translation name = await SeedTwoItemsWithOneNameAsync(QuestDid, otherDid);
        CatalogEntryProgressFilter[] before =
            [.. await FiltersThatShowAsync(QuestDid, "Item"), .. await FiltersThatShowAsync(otherDid, "Item")];

        // Act
        HttpResponseMessage response = await AdminClient().PostAsJsonAsync(
            $"/api/v1/translations/{name.Id.Value}/approve",
            new ApproveTranslationRequest(name.WaitingProposal!.Id.Value, name.UpdatedAt));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe([CatalogEntryProgressFilter.InProgress, CatalogEntryProgressFilter.InProgress]);
        (await FiltersThatShowAsync(QuestDid, "Item")).ShouldBe([CatalogEntryProgressFilter.Complete]);
        (await FiltersThatShowAsync(otherDid, "Item")).ShouldBe([CatalogEntryProgressFilter.Complete]);
    }

    [Fact]
    public async Task List_AfterATextImport_ShouldFilterByTheNewTotalOnceTheCountEnded()
    {
        // Arrange: the import adds a text to the quest's own file.
        await SeedQuestAsync(TranslationStatus.Approved);
        CatalogEntryProgressFilter[] before = await FiltersThatShowAsync(QuestDid);
        ByteArrayContent file = new(Encoding.UTF8.GetBytes(
            $"{FileId}||1||Text 1||NULL||NULL||1\n{FileId}||2||Text 2||NULL||NULL||1"));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using MultipartFormDataContent form = new() { { file, "file", "exported.txt" } };

        // Act
        HttpResponseMessage response =
            await AdminClient().PostAsync($"/api/v1/game-versions/{_versionId.Value}/import", form);
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe([CatalogEntryProgressFilter.Complete]);
        (await FiltersThatShowAsync(QuestDid)).ShouldBe([CatalogEntryProgressFilter.InProgress]);
    }

    [Fact]
    public async Task List_AfterACatalogImport_ShouldFilterTheNewEntriesOnceTheCountEnded()
    {
        // Arrange: the zip replaces the quest with another one over the same texts.
        await SeedQuestAsync(TranslationStatus.Approved, TranslationStatus.Draft);
        CatalogEntryProgressFilter[] before = await FiltersThatShowAsync(QuestDid);
        const int newDid = QuestDid + 1;
        byte[] zip = CompanionZip.OfWithLists((
            CompanionZip.Quests,
            $"""<quests><quest id="{newDid}" name="The new quest" rawName="key:{FileId}:1"/></quests>"""));
        using MultipartFormDataContent form = new()
        {
            { new ByteArrayContent(zip), "file", "companion.zip" },
            { new StringContent("Update 50.4"), "datasetLabel" }
        };

        // Act
        HttpResponseMessage response = await AdminClient().PostAsync($"{Route}/import", form);
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe([CatalogEntryProgressFilter.InProgress]);
        (await FiltersThatShowAsync(newDid)).ShouldBe([CatalogEntryProgressFilter.InProgress]);
        (await FiltersThatShowAsync(QuestDid)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ListCategories_AfterAnApproval_ShouldShowTheNewProgressOnceTheCountEnded()
    {
        // Arrange: the start page reads the same held numbers (#1974).
        Translation[] rows = await SeedQuestAsync(TranslationStatus.Draft, TranslationStatus.Draft);
        CatalogCategoryNumbersResponse before = await NumbersOfTheZoneAsync();

        // Act
        HttpResponseMessage response = await AdminClient().PostAsJsonAsync(
            $"/api/v1/translations/{rows[0].Id.Value}/approve",
            new ApproveTranslationRequest(rows[0].WaitingProposal!.Id.Value, rows[0].UpdatedAt));
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        response.EnsureSuccessStatusCode();
        before.ShouldBe(new CatalogCategoryNumbersResponse("Quest", Category: null, Entries: 1, Approved: 0, TotalSlots: 2));
        (await NumbersOfTheZoneAsync()).ShouldBe(before with { Approved = 1 });
    }

    [Fact]
    public async Task List_AfterASave_ShouldNotHaveCountedTheCatalogAgain()
    {
        // Arrange: a save never changes the approved count or the total. Only the SQL shows that no count ran.
        Translation[] rows = await SeedQuestAsync(TranslationStatus.Untranslated);
        await FiltersThatShowAsync(QuestDid);
        string? shownTextTag = await _factory.ShownTextTagAsync(rows[0].Id);
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        HttpResponseMessage response = await AdminClient().SaveTranslatedTextAsync(rows[0].Id, "Polski", shownTextTag);
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert: the home page numbers were counted, so the worker did its round.
        response.EnsureSuccessStatusCode();
        string[] counts = [.. _factory.ReadContextSqlRecorder.Commands.Where(command => command.Contains("GROUP BY"))];
        counts.ShouldHaveSingleItem().ShouldNotContain("CatalogEntries");
    }

    [Fact]
    public async Task List_AfterAChangeThatAskedForNoCount_ShouldShowTheNewProgressUnderTheOldFilter()
    {
        // Arrange: a write by SQL sends no signal, so it stands for the seconds between an approval and its count.
        await SeedQuestAsync(TranslationStatus.Draft, TranslationStatus.Draft);
        await FiltersThatShowAsync(QuestDid);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"Translations\" SET \"Status\" = 'Approved';");

        // Act
        PaginationResponse<CatalogEntryListItemResponse> untouched = await ListAsync("?progress=Untouched");

        // Assert
        CatalogEntryProgressResponse progress = untouched.Items.ShouldHaveSingleItem().Progress;
        (progress.Approved, progress.TotalSlots).ShouldBe((2, 2));
        (await ListAsync("?progress=Complete")).Items.ShouldBeEmpty();
    }

    public CatalogProgressRefreshTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Translator NewTranslator(string displayName) =>
        Translator.Create(IdentityId.Create(Guid.NewGuid()), DisplayName.Create(displayName).Value, email: null, Now).Value;

    private HttpClient AdminClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin, subject: Guid.NewGuid()));
        return client;
    }

    private async Task<PaginationResponse<CatalogEntryListItemResponse>> ListAsync(string options)
    {
        using HttpClient client = AdminClient();
        return (await client.GetFromJsonAsync<PaginationResponse<CatalogEntryListItemResponse>>(
            $"{Route}{options}", JsonOptions)).ShouldNotBeNull();
    }

    /// <summary>The numbers of the only zone on the start page.</summary>
    private async Task<CatalogCategoryNumbersResponse> NumbersOfTheZoneAsync()
    {
        using HttpClient client = AdminClient();
        CollectionResponse<CatalogCategoryGroupResponse> groups =
            (await client.GetFromJsonAsync<CollectionResponse<CatalogCategoryGroupResponse>>($"{Route}/categories", JsonOptions))
            .ShouldNotBeNull();

        return groups.Items.Single().Rows.Single().Kinds.Single();
    }

    private async Task<CatalogEntryProgressFilter[]> FiltersThatShowAsync(int did, string kind = "Quest")
    {
        List<CatalogEntryProgressFilter> filters = [];
        foreach (CatalogEntryProgressFilter filter in Enum.GetValues<CatalogEntryProgressFilter>())
        {
            if ((await ListAsync($"?kind={kind}&progress={filter}")).Items.Any(item => item.Did == did))
            {
                filters.Add(filter);
            }
        }

        return [.. filters];
    }

    /// <summary>Everything of both items is approved but the name, which is the row this returns.</summary>
    private async Task<Translation> SeedTwoItemsWithOneNameAsync(params int[] dids)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation name = await dbContext.SeedRowInStatusAsync(
            FragmentKey.Create(FileId, 1).Value, TranslationStatus.Draft, _versionId, _authorId, _approverId, Now);
        await dbContext.SeedRowInStatusAsync(
            FragmentKey.Create(FileId, 2).Value, TranslationStatus.Approved, _versionId, _authorId, _approverId, Now);

        foreach (int did in dids)
        {
            await dbContext.SeedCatalogEntryAsync(
                CatalogKind.Item, did, "Cloth Leggings", [("FoundName", null, FileId, 1), ("description", null, FileId, 2)]);
        }

        return name;
    }

    /// <summary>One quest that names only its first text. The rows of its file are all its texts (#1895).</summary>
    private async Task<Translation[]> SeedQuestAsync(params TranslationStatus[] statuses)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        List<Translation> rows = [];
        foreach ((int index, TranslationStatus status) in statuses.Index())
        {
            rows.Add(await dbContext.SeedRowInStatusAsync(
                FragmentKey.Create(FileId, index + 1).Value, status, _versionId, _authorId, _approverId, Now));
        }

        await dbContext.SeedCatalogEntryAsync(CatalogKind.Quest, QuestDid, "The old quest", [("Name", null, FileId, 1)], category: "Shire");
        return [.. rows];
    }
}

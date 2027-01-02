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
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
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

[Collection("TranslationApi")]
public sealed class GetCatalogEntryTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const int QuestDid = 1879048439;
    private const string QuestRoute = "/api/v1/catalog-entries/Quest/1879048439";
    private const string ItemRoute = "/api/v1/catalog-entries/Item/1879048439";
    private const string AuthorName = "Quentin Author";
    private const string ApproverName = "Rosalind Approver";
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private readonly Guid _authorSubject = Guid.NewGuid();
    private readonly Guid _approverSubject = Guid.NewGuid();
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
        Translator author = NewTranslator(_authorSubject, AuthorName);
        Translator approver = NewTranslator(_approverSubject, ApproverName);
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

    [Fact]
    public async Task Get_ExistingEntry_ShouldReturnItsHeaderAndItsSlotsInTheirOrder()
    {
        // Arrange: EF groups the slots by their ids, which are in the order of creation. So the stored order is
        // turned around, and only a sort by SortOrder gives the expected one.
        await SeedEntryAsync(
            CatalogKind.Quest,
            QuestDid,
            [("ObjectiveDialog", 2, FileId, 3), ("Objective", 1, FileId, 2), ("Name", null, FileId, 1)],
            category: "Shire",
            level: -2);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogTextSlots\" SET \"SortOrder\" = 100 - \"SortOrder\";");

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        (entry.Did, entry.Kind, entry.Name, entry.Category, entry.Level)
            .ShouldBe((QuestDid, "Quest", "The Bird and Baby", "Shire", -2));
        entry.Slots.Select(slot => (slot.SortOrder, slot.Role, slot.ObjectiveIndex, slot.FileId, slot.GossipId)).ShouldBe(
        [
            (98, "Name", null, FileId, 1L),
            (99, "Objective", 1, FileId, 2L),
            (100, "ObjectiveDialog", 2, FileId, 3L)
        ]);
    }

    [Theory]
    [InlineData("quest")]
    [InlineData("QUEST")]
    [InlineData("qUeSt")]
    public async Task Get_KindInAnotherLetterCase_ShouldFindTheEntryAndReturnTheStoredKind(string kind)
    {
        // Arrange
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/{kind}/{QuestDid}");

        // Assert
        entry.Kind.ShouldBe("Quest");
        LinkDto self = entry.Links.ShouldHaveSingleItem();
        new Uri(self.Href).AbsolutePath.ShouldBe(QuestRoute);
    }

    [Theory]
    [InlineData("Quest", 1)]
    [InlineData("Deed", 2)]
    public async Task Get_OneDidUnderTwoKinds_ShouldReturnTheEntryOfTheAskedKind(string kind, long expectedGossipId)
    {
        // Arrange: a DID alone does not name an entry (ADR-0086).
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        await SeedEntryAsync(CatalogKind.Deed, QuestDid, [("Name", null, FileId, 2)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/{kind}/{QuestDid}");

        // Assert
        entry.Kind.ShouldBe(kind);
        entry.Slots.ShouldHaveSingleItem().GossipId.ShouldBe(expectedGossipId);
    }

    [Fact]
    public async Task Get_KindThisReleaseDoesNotKnow_ShouldReturnItAsText()
    {
        // Arrange: after a rollback, rows that a newer release imported are still there (ADR-0086 §7).
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogEntries\" SET \"Kind\" = 'NewerKind';");

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/newerkind/{QuestDid}");

        // Assert
        entry.Kind.ShouldBe("NewerKind");
    }

    [Theory]
    [InlineData("Quest", 1879048440)]
    [InlineData("Deed", 1879048439)]
    [InlineData("NoSuchKind", 1879048439)]
    [InlineData("Quest", 0)]
    [InlineData("Quest", -5)]
    [InlineData("Quest", int.MaxValue)]
    public async Task Get_KindAndDidOfNoEntry_ShouldReturn404(string kind, int did)
    {
        // Arrange
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf("translator"));

        // Act
        HttpResponseMessage response = await client.GetAsync($"/api/v1/catalog-entries/{kind}/{did}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        JsonNode problem = JsonNode.Parse(await response.Content.ReadAsStringAsync()).ShouldNotBeNull();
        problem["errorCode"].ShouldNotBeNull().GetValue<string>().ShouldBe("CatalogEntry.NotFound");
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1879048439.5")]
    [InlineData("2147483648")]
    public async Task Get_DidThatIsNoInteger_ShouldReturn404(string did)
    {
        // Arrange
        using HttpClient client = ClientWith(TokenOf("translator"));

        // Act
        HttpResponseMessage response = await client.GetAsync($"/api/v1/catalog-entries/Quest/{did}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_TextsWithoutALiveRow_ShouldKeepTheSlotsWithNoTranslation()
    {
        // Arrange: we never had the first row, and an import removed the second. The other two rows share one
        // half of the missing key each, so a join on one half would find them. One of them is in the quest's own
        // file, so it comes after the named texts.
        await SeedRowAsync(gossipId: 2, TranslationStatus.Draft, removed: true);
        Translation other = await SeedRowAsync(gossipId: 3, TranslationStatus.Draft);
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft, fileId: FileId + 1);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Select(slot => (slot.Role, slot.Translation?.Id))
            .ShouldBe([("Name", null), ("Description", null), ("Other", other.Id)]);
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 1, Approved: 0, Draft: 1, NeedsReview: 0, Untranslated: 0, MissingSlots: 2));
    }

    [Fact]
    public async Task Get_RowsInEveryState_ShouldShowEachRowAndCountItsState()
    {
        // Arrange: the text of the second row is live, so a newer proposal that waits does not change its state.
        await SeedRowAsync(gossipId: 1, TranslationStatus.Approved);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedRowAsync(gossipId: 3, TranslationStatus.Draft);
        await SeedRowAsync(gossipId: 4, TranslationStatus.NeedsReview);
        await SeedRowAsync(gossipId: 5, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 6, TranslationStatus.NothingToTranslate);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [.. Enumerable.Range(1, 7).Select(id => ("Objective", (int?)null, FileId, (long)id))]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Select(slot => slot.Translation?.Status).ShouldBe(
        [
            TranslationStatus.Approved,
            TranslationStatus.Approved,
            TranslationStatus.Draft,
            TranslationStatus.NeedsReview,
            TranslationStatus.Untranslated,
            TranslationStatus.NothingToTranslate,
            null
        ]);
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 5, Approved: 2, Draft: 1, NeedsReview: 1, Untranslated: 1, MissingSlots: 1));
    }

    [Fact]
    public async Task Get_OneRowInTwoSlots_ShouldShowAndCountItInBoth()
    {
        // Arrange
        Translation row = await SeedRowAsync(gossipId: 1, TranslationStatus.Approved);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Objective", 1, FileId, 1), ("Objective", 2, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Select(slot => slot.Translation?.Id).ShouldBe([row.Id, row.Id]);
        entry.Progress.Approved.ShouldBe(2);
        entry.Progress.TotalSlots.ShouldBe(2);
    }

    [Fact]
    public async Task Get_TheBirdAndBaby_ShouldShowAllNineTextsOfItsFile()
    {
        // Arrange: the real keys (Update 50.3). LOTRO Companion names seven of the nine texts (#1895).
        const int birdAndBabyFileId = 620767095;
        long[] gossipIds =
            [228870261, 54354734, 218649169, 94621393, 218649170, 22075073, 22075074, 218649171, 136263297];
        foreach (long gossipId in gossipIds)
        {
            await SeedRowAsync(gossipId, TranslationStatus.Untranslated, fileId: birdAndBabyFileId);
        }

        await SeedEntryAsync(
            CatalogKind.Quest,
            1879048195,
            [
                ("Name", null, birdAndBabyFileId, 228870261),
                ("Description", null, birdAndBabyFileId, 54354734),
                ("Bestowal", null, birdAndBabyFileId, 218649169),
                ("Objective", 1, birdAndBabyFileId, 94621393),
                ("ObjectiveDialog", 1, birdAndBabyFileId, 218649170),
                ("ObjectiveProgress", 1, birdAndBabyFileId, 22075073),
                ("ObjectiveProgress", 1, birdAndBabyFileId, 22075074)
            ]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync("/api/v1/catalog-entries/Quest/1879048195");

        // Assert
        entry.Slots.Select(slot => (slot.Role, slot.GossipId)).ShouldBe(
        [
            ("Name", 228870261L),
            ("Description", 54354734L),
            ("Bestowal", 218649169L),
            ("Objective", 94621393L),
            ("ObjectiveDialog", 218649170L),
            ("ObjectiveProgress", 22075073L),
            ("ObjectiveProgress", 22075074L),
            ("Other", 136263297L),
            ("Other", 218649171L)
        ]);
        entry.Progress.TotalSlots.ShouldBe(9);
    }

    [Theory]
    [InlineData(CatalogKind.Quest)]
    [InlineData(CatalogKind.Deed)]
    public async Task Get_RowsOfTheOwnFileThatTheEntryDoesNotName_ShouldComeLastInTheOrderOfTheirGossipId(CatalogKind kind)
    {
        // Arrange: the stored numbers start at 100, so the numbers of the other texts must go on from there.
        await SeedRowAsync(gossipId: 30, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 10, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 20, TranslationStatus.Untranslated);
        await SeedEntryAsync(kind, QuestDid, [("Name", null, FileId, 40), ("Objective", 3, FileId, 50)]);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogTextSlots\" SET \"SortOrder\" = 100 + \"SortOrder\";");

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/{kind}/{QuestDid}");

        // Assert
        entry.Slots.Select(slot => (slot.SortOrder, slot.Role, slot.ObjectiveIndex, slot.FileId, slot.GossipId)).ShouldBe(
        [
            (100, "Name", null, FileId, 40L),
            (101, "Objective", 3, FileId, 50L),
            (102, "Other", null, FileId, 10L),
            (103, "Other", null, FileId, 20L),
            (104, "Other", null, FileId, 30L)
        ]);
    }

    [Fact]
    public async Task Get_EntryWithNoNameText_ShouldHaveNoOtherTexts()
    {
        // Arrange: only the Name text says which file is the entry's own.
        await SeedRowAsync(gossipId: 2, TranslationStatus.Untranslated);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Description", null, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.ShouldHaveSingleItem().Role.ShouldBe("Description");
    }

    [Fact]
    public async Task Get_EntryOfAnotherKind_ShouldHaveNoOtherTexts()
    {
        // Arrange: only quests and deeds show the texts of their file that nobody names.
        await SeedRowAsync(gossipId: 2, TranslationStatus.Untranslated);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogEntries\" SET \"Kind\" = 'NewerKind';");

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/NewerKind/{QuestDid}");

        // Assert
        entry.Slots.ShouldHaveSingleItem().Role.ShouldBe("Name");
    }

    [Fact]
    public async Task Get_AnItem_ShouldShowItsNameFirstAndCountItAndShowNoOtherRowOfItsFile()
    {
        // Arrange (#374)
        Translation name = await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        Translation description = await SeedRowAsync(gossipId: 2, TranslationStatus.Approved);
        await SeedRowAsync(gossipId: 3, TranslationStatus.Untranslated);
        await SeedEntryAsync(
            CatalogKind.Item, QuestDid, [("FoundName", null, FileId, 1), ("description", null, FileId, 2)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(ItemRoute);

        // Assert
        entry.Slots.Select(slot => (slot.Role, slot.Translation?.Id))
            .ShouldBe([("FoundName", name.Id), ("description", description.Id)]);
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 2, Approved: 1, Draft: 1, NeedsReview: 0, Untranslated: 0, MissingSlots: 0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Get_AnItemWhoseNameHasNoLiveRow_ShouldShowNoNameAndCallOnlyItsOtherTextMissing(bool removed)
    {
        // Arrange: Companion names the plural name, so that one is missing.
        if (removed)
        {
            await SeedRowAsync(gossipId: 1, TranslationStatus.Approved, removed: true);
        }

        await SeedRowAsync(gossipId: 3, TranslationStatus.Approved);
        await SeedEntryAsync(
            CatalogKind.Item,
            QuestDid,
            [("FoundName", null, FileId, 1), ("pluralName", null, FileId, 2), ("description", null, FileId, 3)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(ItemRoute);

        // Assert
        entry.Slots.Select(slot => (slot.Role, HasRow: slot.Translation is not null))
            .ShouldBe([("pluralName", false), ("description", true)]);
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 1, Approved: 1, Draft: 0, NeedsReview: 0, Untranslated: 0, MissingSlots: 1));
    }

    [Fact]
    public async Task Get_AnItemWhoseNameTextComesLater_ShouldShowItWithNoNewCatalogImport()
    {
        // Arrange
        await SeedEntryAsync(
            CatalogKind.Item, QuestDid, [("FoundName", null, FileId, 1), ("description", null, FileId, 2)]);
        CatalogEntryDetailResponse before = await GetEntryAsync(ItemRoute);

        // Act
        await SeedRowAsync(gossipId: 1, TranslationStatus.Untranslated);
        CatalogEntryDetailResponse after = await GetEntryAsync(ItemRoute);

        // Assert
        before.Slots.Select(slot => slot.Role).ShouldBe(["description"]);
        after.Slots.Select(slot => slot.Role).ShouldBe(["FoundName", "description"]);
    }

    [Theory]
    [InlineData("quest")]
    [InlineData("QUEST")]
    public async Task Get_KindInAnotherLetterCase_ShouldStillShowTheOtherTexts(string kind)
    {
        // Arrange
        await SeedRowAsync(gossipId: 2, TranslationStatus.Untranslated);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/{kind}/{QuestDid}");

        // Assert
        entry.Slots.Select(slot => (slot.Role, slot.GossipId)).ShouldBe([("Name", 1L), ("Other", 2L)]);
    }

    [Fact]
    public async Task Get_OneDidUnderTwoKinds_ShouldShowTheOtherTextsOfTheAskedKindOnly()
    {
        // Arrange
        await SeedRowAsync(gossipId: 2, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Untranslated, fileId: FileId + 1);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        await SeedEntryAsync(CatalogKind.Deed, QuestDid, [("Name", null, FileId + 1, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Select(slot => (slot.Role, slot.FileId, slot.GossipId))
            .ShouldBe([("Name", FileId, 1L), ("Other", FileId, 2L)]);
    }

    [Fact]
    public async Task Get_NamedTextOfAnotherFileWithTheSameGossipId_ShouldNotHideTheRowOfTheOwnFile()
    {
        // Arrange: four real deeds name such a text.
        await SeedRowAsync(gossipId: 7, TranslationStatus.Untranslated);
        await SeedEntryAsync(
            CatalogKind.Deed, QuestDid, [("Name", null, FileId, 1), ("ObjectiveProgress", 1, FileId + 1, 7)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/Deed/{QuestDid}");

        // Assert
        entry.Slots.Select(slot => (slot.Role, slot.FileId, slot.GossipId)).ShouldBe(
        [
            ("Name", FileId, 1L),
            ("ObjectiveProgress", FileId + 1, 7L),
            ("Other", FileId, 7L)
        ]);
    }

    [Fact]
    public async Task Get_RemovedRowOrRowOfAnotherFile_ShouldNotBeAmongTheOtherTexts()
    {
        // Arrange: nobody names the removed row, so it is not missing either.
        await SeedRowAsync(gossipId: 1, TranslationStatus.Approved);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Approved, removed: true);
        await SeedRowAsync(gossipId: 3, TranslationStatus.Approved, fileId: FileId + 1);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.ShouldHaveSingleItem().Role.ShouldBe("Name");
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 1, Approved: 1, Draft: 0, NeedsReview: 0, Untranslated: 0, MissingSlots: 0));
    }

    [Fact]
    public async Task Get_OtherTextsInEveryState_ShouldCountThemLikeNamedTexts()
    {
        // Arrange
        await SeedRowAsync(gossipId: 1, TranslationStatus.Approved);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedRowAsync(gossipId: 3, TranslationStatus.Draft);
        await SeedRowAsync(gossipId: 4, TranslationStatus.NeedsReview);
        await SeedRowAsync(gossipId: 5, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 6, TranslationStatus.NothingToTranslate);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Where(slot => slot.Role == "Other").Select(slot => slot.Translation?.Status).ShouldBe(
        [
            TranslationStatus.Approved,
            TranslationStatus.Draft,
            TranslationStatus.NeedsReview,
            TranslationStatus.Untranslated,
            TranslationStatus.NothingToTranslate
        ]);
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 5, Approved: 2, Draft: 1, NeedsReview: 1, Untranslated: 1, MissingSlots: 0));
    }

    [Theory]
    [InlineData(QuestDid, new[] { "Name 1", "Description 2", "Other 3" })]
    [InlineData(QuestDid + 1, new[] { "Name 1", "Description 3", "Other 2" })]
    public async Task Get_TwoQuestsOnOneFile_ShouldEachShowTheTextsOnlyTheOtherOneNames(int did, string[] expectedTexts)
    {
        // Arrange
        await SeedRowAsync(gossipId: 1, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 3, TranslationStatus.Untranslated);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid + 1, [("Name", null, FileId, 1), ("Description", null, FileId, 3)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/Quest/{did}");

        // Assert
        entry.Slots.Select(slot => $"{slot.Role} {slot.GossipId}").ShouldBe(expectedTexts);
    }

    [Fact]
    public async Task Get_WhenAnImportLandsBetweenTheTwoStatements_ShouldStillShowEveryTextOnce()
    {
        // Arrange: an import replaces the entry, so it gets a new id right before the second statement. The new
        // version no longer names the second text, which the first statement already read.
        await SeedRowAsync(gossipId: 2, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 3, TranslationStatus.Untranslated);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);
        bool replaced = false;
        _factory.ReadContextSqlRecorder.BeforeCommand = command =>
        {
            if (!replaced && command.Contains("NOT EXISTS"))
            {
                replaced = true;
                _factory.ExecuteSqlAsync("DELETE FROM translation.\"CatalogEntries\";").GetAwaiter().GetResult();
                SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]).GetAwaiter().GetResult();
            }
        };

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        replaced.ShouldBeTrue();
        entry.Slots.Select(slot => (slot.SortOrder, slot.Role, slot.GossipId))
            .ShouldBe([(0, "Name", 1L), (1, "Description", 2L), (2, "Other", 3L)]);
    }

    [Fact]
    public async Task Get_EveryEntryAndEveryRow_ShouldAgreeOnTheOtherTexts()
    {
        // Arrange: the page of an entry and the detail of a row show the two ends of one rule. Entry 1 and 2 share
        // a file, 3 names a text of that file too, 4 has no name and 5 is of another kind.
        List<Translation> rows = [];
        foreach ((int fileId, long gossipId, bool removed) in new (int, long, bool)[]
                 {
                     (FileId, 1, false), (FileId, 2, false), (FileId, 3, false), (FileId, 4, false), (FileId, 5, true),
                     (FileId + 1, 1, false), (FileId + 1, 3, false), (FileId + 2, 1, false), (FileId + 2, 2, false)
                 })
        {
            rows.Add(await SeedRowAsync(gossipId, TranslationStatus.Untranslated, removed: removed, fileId: fileId));
        }

        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid + 1, [("Name", null, FileId, 1), ("Description", null, FileId, 3)]);
        await SeedEntryAsync(CatalogKind.Deed, QuestDid, [("Name", null, FileId + 1, 1), ("LoreInfo", 1, FileId, 3)]);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid + 2, [("Description", null, FileId, 4)]);
        await SeedEntryAsync(CatalogKind.Deed, QuestDid + 3, [("Name", null, FileId + 2, 1)]);
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"CatalogEntries\" SET \"Kind\" = 'NewerKind' WHERE \"Did\" = {QuestDid + 3};");
        using HttpClient client = ClientWith(TokenOf("translator"));
        (string Kind, int Did)[] entries =
            [("Quest", QuestDid), ("Quest", QuestDid + 1), ("Deed", QuestDid), ("Quest", QuestDid + 2), ("NewerKind", QuestDid + 3)];

        // Act
        List<(string Kind, int Did, int FileId, long GossipId)> fromEntries = [];
        foreach ((string kind, int did) in entries)
        {
            CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/{kind}/{did}");
            fromEntries.AddRange(entry.Slots
                .Where(slot => slot.Role == "Other")
                .Select(slot => (entry.Kind, entry.Did, slot.FileId, slot.GossipId)));
        }

        List<(string Kind, int Did, int FileId, long GossipId)> fromRows = [];
        foreach (Translation row in rows)
        {
            TranslationDetailResponse detail =
                (await client.GetFromJsonAsync<TranslationDetailResponse>($"/api/v1/translations/{row.Id.Value}", JsonOptions))
                .ShouldNotBeNull();
            fromRows.AddRange(detail.Memberships
                .Where(membership => membership.Role == "Other")
                .Select(membership => (membership.Kind, membership.Did, detail.FileId, detail.GossipId)));
        }

        // Assert
        (string, int, int, long)[] expected =
        [
            ("Quest", QuestDid, FileId, 3L),
            ("Quest", QuestDid, FileId, 4L),
            ("Quest", QuestDid + 1, FileId, 2L),
            ("Quest", QuestDid + 1, FileId, 4L),
            ("Deed", QuestDid, FileId + 1, 3L)
        ];
        fromEntries.ShouldBe(expected, ignoreOrder: true);
        fromRows.ShouldBe(expected, ignoreOrder: true);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("translator")]
    public async Task Get_SignedInCaller_ShouldShowEachRowExactlyAsTheTranslationListDoes(string callerKind)
    {
        // Arrange: raw JSON, so a field that is added to the list later is compared too. Only the place differs:
        // it is a position in the list. The rows show all three kinds of proposal to approve, and none, first as
        // named texts and then as other texts.
        foreach (long firstId in new long[] { 1, 5 })
        {
            await SeedRowAsync(firstId, TranslationStatus.Draft);
            await SeedRowAsync(firstId + 1, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
            await SeedRowAsync(firstId + 2, TranslationStatus.NeedsReview);
            await SeedRowAsync(firstId + 3, TranslationStatus.Untranslated);
        }

        await SeedEntryAsync(
            CatalogKind.Quest,
            QuestDid,
            [("Name", null, FileId, 1), ("Objective", 1, FileId, 2), ("Objective", 2, FileId, 3), ("Objective", 3, FileId, 4)]);
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        JsonNode list = await GetHateoasJsonAsync(client, "/api/v1/translations");
        JsonNode entry = await GetHateoasJsonAsync(client, QuestRoute);

        // Assert
        JsonObject[] items = [.. list["items"].ShouldNotBeNull().AsArray().Select(item => item.ShouldNotBeNull().AsObject())];
        JsonObject[] translations =
        [
            .. entry["slots"].ShouldNotBeNull().AsArray()
                .Select(slot => slot.ShouldNotBeNull()["translation"].ShouldNotBeNull().AsObject())
        ];
        items.ShouldAllBe(item => item["place"] != null);
        translations.ShouldAllBe(translation => translation.ContainsKey("place") && translation["place"] == null);
        foreach (JsonObject item in items.Concat(translations))
        {
            item.Remove("place");
        }

        items.Length.ShouldBe(8);
        translations.Select(translation => translation.ToJsonString()).ShouldBe(items.Select(item => item.ToJsonString()));
    }

    [Theory]
    [InlineData("none", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    [InlineData("unknown-key", HttpStatusCode.Unauthorized)]
    [InlineData("malformed", HttpStatusCode.Unauthorized)]
    [InlineData("service", HttpStatusCode.Forbidden)]
    [InlineData("unknown-role", HttpStatusCode.Forbidden)]
    [InlineData("translator", HttpStatusCode.OK)]
    [InlineData("reviewer", HttpStatusCode.OK)]
    [InlineData("admin", HttpStatusCode.OK)]
    public async Task Get_AsAnyCaller_ShouldAnswerOnlySignedInPeople(string callerKind, HttpStatusCode expectedStatus)
    {
        // Arrange: a refused caller must not wake the database (#1955).
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        _factory.ReadContextSqlRecorder.Clear();
        _factory.WriteContextSqlRecorder.Clear();
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        HttpResponseMessage response = await client.GetAsync(QuestRoute);

        // Assert
        response.StatusCode.ShouldBe(expectedStatus);
        _factory.ReadContextSqlRecorder.Commands.Concat(_factory.WriteContextSqlRecorder.Commands).Any()
            .ShouldBe(expectedStatus is HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("translator")]
    [InlineData("admin")]
    [InlineData("reviewer")]
    public async Task Get_SignedInCallerOfAnyRole_ShouldNameTheAuthor(string callerKind)
    {
        // Arrange
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        CatalogEntryDetailResponse entry =
            (await client.GetFromJsonAsync<CatalogEntryDetailResponse>(QuestRoute, JsonOptions)).ShouldNotBeNull();

        // Assert
        TranslationListItemResponse translation = entry.Slots.ShouldHaveSingleItem().Translation.ShouldNotBeNull();
        translation.Submitter.ShouldBe(new TranslatorSummaryResponse(_authorId, AuthorName));
    }

    [Theory]
    [InlineData("translator", new[] { Rels.Self })]
    [InlineData("reviewer", new[] { Rels.Self })]
    [InlineData("admin", new[] { Rels.Self, Rels.BulkApprove })]
    public async Task Get_AsHypermedia_ShouldOfferTheBulkApproveOnlyToAnAdmin(string callerKind, string[] expectedRels)
    {
        // Arrange
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        JsonNode entry = await GetHateoasJsonAsync(client, QuestRoute);

        // Assert
        entry["links"].ShouldNotBeNull().AsArray()
            .Select(link => link.ShouldNotBeNull()["rel"].ShouldNotBeNull().GetValue<string>())
            .ShouldBe(expectedRels);
    }

    [Fact]
    public async Task Get_AsPlainJson_ShouldCarryNoLinks()
    {
        // Arrange
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf("admin"));

        // Act
        string body = await client.GetStringAsync(QuestRoute);

        // Assert
        body.ShouldNotContain("\"links\"");
    }

    [Fact]
    public async Task Get_ExistingEntry_ShouldNotShowOurOwnIdOfIt()
    {
        // Arrange: it changes on every import, so no client may keep it (ADR-0086 §3).
        CatalogEntry entry = await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf("admin"));

        // Act
        JsonNode body = await GetHateoasJsonAsync(client, QuestRoute);

        // Assert
        body.ToJsonString().ShouldNotContain(entry.Id.Value.ToString(), Case.Insensitive);
    }

    [Fact]
    public async Task Get_ExistingEntry_ShouldReadItsNamedTextsInOneStatementAndTheOthersInASecond()
    {
        // Arrange: with the named texts in a statement of their own, an import in between gives an entry with no
        // texts (ADR-0086 §3), and a ROW_NUMBER would number every live translation first.
        await SeedRowAsync(gossipId: 1, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedRowAsync(gossipId: 3, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Count.ShouldBe(3);
        IReadOnlyList<string> statements = _factory.ReadContextSqlRecorder.Commands;
        statements.Count.ShouldBe(2);
        statements.ShouldAllBe(statement => !statement.Contains("ROW_NUMBER", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Get_ExistingEntry_ShouldWriteNothing()
    {
        // Arrange: the catalog never changes a translation (spec 0008). The first request looks up the caller's
        // profile in the write database and keeps it in memory, so it goes before the count.
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf("translator"));
        await GetHateoasJsonAsync(client, QuestRoute);
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        JsonNode entry = await GetHateoasJsonAsync(client, QuestRoute);

        // Assert
        entry["slots"].ShouldNotBeNull().AsArray().ShouldHaveSingleItem().ShouldNotBeNull()["translation"].ShouldNotBeNull();
        _factory.WriteContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    public GetCatalogEntryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Translator NewTranslator(Guid subject, string displayName) =>
        Translator.Create(IdentityId.Create(subject), DisplayName.Create(displayName).Value, email: null, Now).Value;

    private string? TokenOf(string callerKind) => callerKind switch
    {
        "none" => null,
        "expired" => TranslationSystemApiFactory.CreateExpiredAccessToken(_authorSubject),
        "unknown-key" => TranslationSystemApiFactory.CreateTokenSignedWithUnknownKey(),
        "malformed" => "not-a-jwt",
        "service" => TranslationSystemApiFactory.CreateServiceAccessToken(),
        "translator" => TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator),
        "admin" => TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin),
        "reviewer" => TranslationSystemApiFactory.CreateAccessTokenWithRoles(
            Guid.NewGuid(), AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer),
        "unknown-role" => TranslationSystemApiFactory.CreateAccessToken("NotARole"),
        _ => throw new ArgumentOutOfRangeException(nameof(callerKind), callerKind, null)
    };

    private HttpClient ClientWith(string? token)
    {
        HttpClient client = _factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    /// <summary>As a translator, with links.</summary>
    private async Task<CatalogEntryDetailResponse> GetEntryAsync(string route) =>
        (await GetHateoasJsonAsync(ClientWith(TokenOf("translator")), route))
        .Deserialize<CatalogEntryDetailResponse>(JsonOptions).ShouldNotBeNull();

    private static async Task<JsonNode> GetHateoasJsonAsync(HttpClient client, string route)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, route);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));

        using HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return JsonNode.Parse(await response.Content.ReadAsStringAsync()).ShouldNotBeNull();
    }

    private async Task<CatalogEntry> SeedEntryAsync(
        CatalogKind kind,
        int did,
        (string Role, int? ObjectiveIndex, int FileId, long GossipId)[] texts,
        string? category = null,
        int? level = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.SeedCatalogEntryAsync(kind, did, "The Bird and Baby", texts, category, level);
    }

    private async Task<Translation> SeedRowAsync(
        long gossipId,
        TranslationStatus status,
        string? waitingCorrection = null,
        bool removed = false,
        int fileId = FileId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.SeedRowInStatusAsync(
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

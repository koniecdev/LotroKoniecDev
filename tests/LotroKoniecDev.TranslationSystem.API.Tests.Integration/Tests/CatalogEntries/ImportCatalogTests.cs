using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.CatalogEntries;

/// <summary>
/// The import of a LOTRO Companion zip (spec 0008, ADR-0086). What the zip reader finds and refuses, case by case,
/// is in <c>CompanionZipReaderTests</c>.
/// </summary>
[Collection("TranslationApi")]
public sealed class ImportCatalogTests : IAsyncLifetime
{
    private const string ImportRoute = "/api/v1/catalog-entries/import";
    private const string BirdAndBabyRoute = "/api/v1/catalog-entries/Quest/1879048195";
    private const int BirdAndBabyFileId = 620767095;
    private const string Label = "Update 50.4";
    private static readonly DateTimeOffset SeededAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);

    private readonly TranslationSystemApiFactory _factory;
    private readonly Guid _adminSubject = Guid.NewGuid();

    public Task InitializeAsync() => _factory.ResetDatabaseAsync(
        "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Import_EveryFixture_ShouldCountTheEntriesAndTheSlotsWithALiveRow()
    {
        // Arrange: two slots of one quest share the first row, and a row with nothing to translate is a live one.
        // The removed row counts as missing.
        await SeedRowsAsync(
            (620895125, 22075074, "Wait", Removed: false),
            (620864643, 228870261, "TBD", Removed: false),
            (620793638, 228870261, "Trolls in the Ettenmoors", Removed: true),
            (620767446, 228870261, "Lore of the Blade", Removed: false));
        using HttpClient client = AdminClient();

        // Act
        CatalogImportSummary summary = await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        summary.DatasetLabel.ShouldBe(Label);
        summary.PerKind.ShouldBe(
        [
            new CatalogKindImportSummary("Quest", Entries: 8, Slots: 71, MatchedSlots: 3, DanglingSlots: 68),
            new CatalogKindImportSummary("Deed", Entries: 4, Slots: 33, MatchedSlots: 1, DanglingSlots: 32)
        ]);
        summary.Warnings.ShouldBeEmpty();
        (await CountAsync("CatalogEntries"), await CountAsync("CatalogTextSlots")).ShouldBe((12, 104));
    }

    [Fact]
    public async Task Import_TheBirdAndBaby_ShouldJoinEveryTextToItsRowByTheKey()
    {
        // Arrange
        long[] gossipIds = [228870261, 54354734, 218649169, 94621393, 218649170, 22075073, 22075074];
        await SeedRowsAsync([.. gossipIds.Select(gossipId =>
            (BirdAndBabyFileId, gossipId, $"Text {gossipId}", Removed: false))]);
        using HttpClient client = AdminClient();

        // Act
        await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        CatalogEntryDetailResponse entry =
            (await client.GetFromJsonAsync<CatalogEntryDetailResponse>(BirdAndBabyRoute, JsonOptions))!;
        (entry.Name, entry.Category, entry.Level).ShouldBe(("The Bird and Baby", "Shire", 7));
        entry.Slots.Select(slot => (slot.SortOrder, slot.Role, slot.ObjectiveIndex, slot.Translation?.SourceText)).ShouldBe(
        [
            (0, "Name", null, "Text 228870261"),
            (1, "Description", null, "Text 54354734"),
            (2, "Bestowal", null, "Text 218649169"),
            (3, "Objective", 1, "Text 94621393"),
            (4, "ObjectiveDialog", 1, "Text 218649170"),
            (5, "ObjectiveProgress", 1, "Text 22075073"),
            (6, "ObjectiveProgress", 1, "Text 22075074")
        ]);
    }

    [Fact]
    public async Task Import_TheSameZipTwice_ShouldKeepTheSameDataAndTwoRecordsOfTheImport()
    {
        // Arrange
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        List<string> firstData = await ReadCatalogWithoutIdsAsync();

        // Act
        CatalogImportSummary summary = await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        summary.PerKind.Sum(kind => kind.Entries).ShouldBe(12);
        firstData.Count.ShouldBe(104);
        (await ReadCatalogWithoutIdsAsync()).ShouldBe(firstData);
        (await CountAsync("CatalogEntries"), await CountAsync("CompanionDatasets")).ShouldBe((12, 2));
    }

    [Fact]
    public async Task Import_TheSameZipTwice_ShouldKeepTheSameStartPage()
    {
        // Arrange
        const string startPageRoute = "/api/v1/catalog-entries/categories";
        await SeedRowsAsync(
            (BirdAndBabyFileId, 228870261, "The Bird and Baby", Removed: false),
            (BirdAndBabyFileId, 54354734, "Go there", Removed: false));
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        await _factory.WaitForArtifactRebuildQuiesceAsync();
        string before = await client.GetStringAsync(startPageRoute);

        // Act
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        await _factory.WaitForArtifactRebuildQuiesceAsync();

        // Assert
        before.ShouldContain("\"name\":\"Shire\"");
        (await client.GetStringAsync(startPageRoute)).ShouldBe(before);
    }

    [Fact]
    public async Task Import_OnlyTheQuestFile_ShouldReplaceTheQuestsAndLeaveTheDeedsAsTheyAre()
    {
        // Arrange
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        List<string> deeds = await ReadRowsAsync("CatalogEntries", "\"Kind\" = 'Deed'");
        byte[] zip = CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1)));

        // Act
        CatalogImportSummary summary = await ImportAsync(client, zip);

        // Assert
        summary.PerKind.ShouldBe([new CatalogKindImportSummary("Quest", Entries: 1, Slots: 1, MatchedSlots: 0, DanglingSlots: 1)]);
        summary.Warnings.ShouldBeEmpty();
        deeds.Count.ShouldBe(4);
        (await ReadRowsAsync("CatalogEntries", "\"Kind\" = 'Deed'")).ShouldBe(deeds);
        (await CountAsync("CatalogEntries"), await CountAsync("CatalogTextSlots")).ShouldBe((5, 34));
    }

    [Fact]
    public async Task Import_TheItemsAlone_ShouldStoreThemWithTheirNamesAndLeaveTheQuestsAndTheDeedsAsTheyAre()
    {
        // Arrange: the catalog has zones already, and the class "Armour: Legs" must not read as a new one. Only the name
        // and the description of the first item have a row.
        await SeedRowsAsync(
            (620757608, 228870261, "Blackwold-recruit's Pack", Removed: false),
            (620757608, 54354734, "A worn pack", Removed: false));
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        List<string> others = await ReadRowsAsync("CatalogEntries");

        // Act
        CatalogImportSummary summary = await ImportAsync(client, CompanionZip.OfItemFixtures());

        // Assert
        summary.PerKind.ShouldBe([new CatalogKindImportSummary("Item", Entries: 10, Slots: 23, MatchedSlots: 2, DanglingSlots: 21)]);
        summary.Warnings.Select(warning => (warning.Code, warning.File, warning.Count)).ShouldBe(
            [("CatalogImport.RecordWithoutTexts", "items.xml", 2), ("CatalogImport.RecordWithoutName", "items.xml", 1)]);
        (await ReadRowsAsync("CatalogEntries", "\"Kind\" <> 'Item'")).ShouldBe(others);
        CatalogEntryDetailResponse item = (await client.GetFromJsonAsync<CatalogEntryDetailResponse>(
            "/api/v1/catalog-entries/Item/1879049252", JsonOptions))!;
        (item.Name, item.Category, item.Level).ShouldBe(("Blackwold-recruit's Pack", "Quest Item", 1));
        item.Slots.Select(slot => (slot.Role, slot.Translation?.SourceText)).ShouldBe(
            [("FoundName", "Blackwold-recruit's Pack"), ("pluralName", null), ("description", "A worn pack")]);
    }

    [Fact]
    public async Task Import_OnlyTheQuestFile_ShouldLeaveTheItemsAsTheyAre()
    {
        // Arrange
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfItemFixtures());
        List<string> items = await ReadRowsAsync("CatalogEntries");

        // Act
        await ImportAsync(client, CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1))));

        // Assert
        items.Count.ShouldBe(10);
        (await ReadRowsAsync("CatalogEntries", "\"Kind\" = 'Item'")).ShouldBe(items);
        (await CountAsync("CatalogTextSlots")).ShouldBe(24);
    }

    [Fact]
    public async Task Import_ThreeThousandItems_ShouldStoreEveryTextOfThem()
    {
        // Arrange: every item has two texts of its own and one in an element inside it, and the import finds its name.
        string items = string.Concat(Enumerable.Range(0, 3_000).Select(index =>
            $"""
             <item key="{1879048192 + index}" name="Item {index}" level="{index % 150}" class="27" pluralName="key:{620756992 + index}:2" description="key:{620756992 + index}:1">
             <stats><stat descriptionOverride="key:{620756992 + index}:3"/><stat descriptionOverride="-"/></stats>
             </item>
             """));
        using HttpClient client = AdminClient();

        // Act
        CatalogImportSummary summary =
            await ImportAsync(client, CompanionZip.OfWithLists((CompanionZip.Items, $"<items>{items}</items>")));

        // Assert
        CatalogKindImportSummary counts = summary.PerKind.ShouldHaveSingleItem();
        (counts.Kind, counts.Entries, counts.Slots).ShouldBe(("Item", 3_000, 12_000));
        (await CountAsync("CatalogEntries"), await CountAsync("CatalogTextSlots")).ShouldBe((3_000, 12_000));
    }

    [Fact]
    public async Task Import_AnItemWithAnotherNameInTheSameGameFile_ShouldTakeTheNameOfTheFileAway()
    {
        // Arrange
        const string sword = """<item key="1879048192" name="Sword" description="key:620756992:1"/>""";
        const string bow = """<item key="1879048193" name="Bow" description="key:620756992:1"/>""";
        const string rolesSql = "SELECT \"Role\" AS \"Value\" FROM translation.\"CatalogTextSlots\" ORDER BY \"SortOrder\"";
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfWithLists((CompanionZip.Items, $"<items>{sword}</items>")));
        List<string> before = await QueryAsync(rolesSql);

        // Act
        await ImportAsync(client, CompanionZip.OfWithLists((CompanionZip.Items, $"<items>{sword}{bow}</items>")));

        // Assert
        before.ShouldBe(["FoundName", "description"]);
        (await QueryAsync(rolesSql)).ShouldBe(["description", "description"]);
    }

    [Fact]
    public async Task Import_NamesNoRulePlacesAndNewZones_ShouldTellTheAdminAboutBothOnce()
    {
        // Arrange: the fixtures bring zones such as the Shire. The deeds come later, so their place is worked out with
        // the names of the quests that stay.
        using HttpClient client = AdminClient();
        CatalogImportSummary first = await ImportAsync(client, CompanionZip.OfEveryFixture());
        byte[] quests = ZipWithCategories(CompanionZip.Quests, "Shire", "Newland: East", "A Brand New Thing");
        byte[] deeds = ZipWithCategories(CompanionZip.Deeds, "Newland", "East");

        // Act
        CatalogImportSummary second = await ImportAsync(client, quests);
        CatalogImportSummary third = await ImportAsync(client, quests);
        CatalogImportSummary onlyDeeds = await ImportAsync(client, deeds);

        // Assert: a name with no group is named after every import, until it gets its line.
        first.Warnings.ShouldBeEmpty();
        second.Warnings.Select(warning => (warning.Code, warning.File, warning.Details.Single())).ShouldBe(
        [
            ("CatalogImport.CategoryWithoutGroup", "quests.xml", "A Brand New Thing"),
            ("CatalogImport.NewZone", "quests.xml", "Newland")
        ]);
        third.Warnings.Select(warning => warning.Code).ShouldBe(["CatalogImport.CategoryWithoutGroup"]);
        onlyDeeds.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_ANewZoneWhenOnlyTheAnswerOfTheCommitIsLost_ShouldStillNameTheZone()
    {
        // Arrange: the second attempt finds the first one done. By then the catalog has the zone already.
        using HttpClient firstClient = AdminClient();
        await ImportAsync(firstClient, CompanionZip.OfEveryFixture());
        LoseTheFirstCommit interceptor = new(afterTheCommit: true, SavesTheDataset);
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host);

        // Act
        CatalogImportSummary summary =
            await ImportAsync(client, ZipWithCategories(CompanionZip.Quests, "Shire", "Newland: East"));

        // Assert
        interceptor.Commits.ShouldBe(1);
        summary.Warnings.ShouldHaveSingleItem().Details.ShouldBe(["Newland"]);
    }

    [Fact]
    public async Task Import_WhenTheTablesHoldRowsThisReleaseCannotLoad_ShouldStillReplaceTheKind()
    {
        // Arrange: a DID outside the accepted range, and a kind of a later release, also in the import record. A load
        // of any of them fails, and an import is the only way to replace them (ADR-0086).
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        await _factory.ExecuteSqlAsync(
            """
            UPDATE translation."CatalogEntries" SET "Did" = 5 WHERE "Kind" = 'Quest' AND "Did" = 1879048195;
            INSERT INTO translation."CatalogEntries" ("Id", "Did", "Kind", "Name")
            VALUES (gen_random_uuid(), 1879048200, 'Starship', 'A kind of a later release');
            UPDATE translation."CompanionDatasets"
            SET "PerKind" = '[{{"Kind":"Starship","Entries":1,"Slots":1,"MatchedSlots":0,"DanglingSlots":1}}]';
            """);
        List<string> rowsWithTheBadDid = await ReadRowsAsync("CatalogEntries", "\"Did\" = 5");

        // Act
        await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        rowsWithTheBadDid.Count.ShouldBe(1);
        (await ReadRowsAsync("CatalogEntries", "\"Did\" = 5")).ShouldBeEmpty();
        (await ReadRowsAsync("CatalogEntries", "\"Kind\" = 'Quest'")).Count.ShouldBe(8);
        (await ReadRowsAsync("CatalogEntries", "\"Kind\" = 'Starship'")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Import_MoreEntriesThanOneSaveTakes_ShouldHoldNoEntryOfAnEarlierSave()
    {
        // Arrange: a save takes 2,000 rows, so 1,000 entries with one text. With older entries still tracked, every
        // save would look through all of them.
        SavedGroupsRecorder saves = new();
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(saves);
        using HttpClient client = AdminClient(host);

        // Act
        await ImportAsync(client, CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1_001))));

        // Assert
        saves.LeftoverEntries.ShouldBe([0, 0]);
        saves.Texts.ShouldBe([1_000, 1]);
    }

    [Fact]
    public async Task Import_EntriesWithManyTexts_ShouldSaveFewerOfThemTogether()
    {
        // Arrange: a text takes about 4 KB of memory while it is saved. Two entries fit into one save, and the second
        // save shows that a new group counts its rows from zero.
        string texts = string.Concat(Enumerable.Repeat("<endDialog text=\"key:620756992:1\"/>", 899));
        string quests = string.Concat(Enumerable.Range(0, 5).Select(index =>
            $"""<quest id="{1879048192 + index}" name="Quest {index}" rawName="key:620756992:{index}">{texts}</quest>"""));
        SavedGroupsRecorder saves = new();
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(saves);
        using HttpClient client = AdminClient(host);

        // Act
        await ImportAsync(client, CompanionZip.OfWithLists((CompanionZip.Quests, $"<quests>{quests}</quests>")));

        // Assert
        saves.Texts.ShouldBe([1_800, 1_800, 900]);
        (await CountAsync("CatalogTextSlots")).ShouldBe(4_500);
    }

    [Fact]
    public async Task Import_MoreEntriesThanOneSaveTakes_ShouldStoreAllOfThem()
    {
        // Arrange: a save takes 2,000 rows, so 1,000 entries with one text.
        using HttpClient client = AdminClient();

        // Act
        await ImportAsync(client, CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1_001))));

        // Assert
        (await CountAsync("CatalogEntries"), await CountAsync("CatalogTextSlots")).ShouldBe((1_001, 1_001));
    }

    [Theory]
    [InlineData("a text file", "CatalogImport.NotAZip")]
    [InlineData("a file shorter than any zip", "CatalogImport.NotAZip")]
    [InlineData("an empty file", "CatalogImport.NotAZip")]
    [InlineData("no known file", "CatalogImport.NoKnownFile")]
    [InlineData("the same file twice", "CatalogImport.SameFileTwice")]
    [InlineData("no category list", "CatalogImport.CategoryListMissing")]
    [InlineData("broken XML", "CatalogImport.ParseFailed")]
    [InlineData("a broken text key", "CatalogImport.ParseFailed")]
    [InlineData("the same id twice", "CatalogImport.ParseFailed")]
    [InlineData("no entries", "CatalogImport.NoEntries")]
    public async Task Import_AZipThatIsRefused_ShouldAnswer422AndChangeNothing(string defect, string expectedCode)
    {
        // Arrange: the quests stand before the broken deeds, so a write that starts too early would show.
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        List<string> before = await ReadWholeCatalogAsync();
        byte[] upload = defect switch
        {
            "a text file" => Encoding.UTF8.GetBytes(QuestsXml(count: 1)),
            "a file shorter than any zip" => "quests.xml"u8.ToArray(),
            "an empty file" => [],
            "no known file" => CompanionZip.Of(("lore/geoAreas.xml", "<geoAreas/>")),
            "the same file twice" => CompanionZip.Of(
                (CompanionZip.Quests, QuestsXml(count: 1)), ("backup/quests.xml", QuestsXml(count: 1))),
            "no category list" => CompanionZip.Of((CompanionZip.Quests, QuestsXml(count: 1))),
            "broken XML" => WithDeeds("<deeds><deed>"),
            "a broken text key" => WithDeeds("""<deeds><deed id="1879048666" name="Lore" rawName="key:1"/></deeds>"""),
            "the same id twice" => WithDeeds(
                """
                <deeds>
                <deed id="1879048666" name="Lore" rawName="key:620767446:1"/>
                <deed id="1879048666" name="Lore" rawName="key:620767446:2"/>
                </deeds>
                """),
            "no entries" => WithDeeds("<deeds/>"),
            _ => throw new ArgumentOutOfRangeException(nameof(defect), defect, null)
        };

        // Act
        using HttpResponseMessage response = await client.PostAsync(ImportRoute, Form(upload));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe(expectedCode);
        (await ReadWholeCatalogAsync()).ShouldBe(before);

        static byte[] WithDeeds(string deeds) =>
            CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1)), (CompanionZip.Deeds, deeds));
    }

    [Fact]
    public async Task Import_UnpackedSizeOverTheSetting_ShouldAnswer422()
    {
        // Arrange
        await using WebApplicationFactory<Program> host = HostWith("CatalogImport:MaxUnpackedBytes", 1_000);
        using HttpClient client = AdminClient(host);

        // Act
        using HttpResponseMessage response = await client.PostAsync(ImportRoute, Form(CompanionZip.OfEveryFixture()));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("CatalogImport.UnpackedTooLarge");
        (await ReadWholeCatalogAsync()).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "CompanionDataset.Label.NullOrEmpty")]
    [InlineData(" ", "CompanionDataset.Label.NullOrEmpty")]
    [InlineData("too long", "CompanionDataset.Label.LongerThanAllowed")]
    public async Task Import_LabelThatIsRefused_ShouldAnswer400AndChangeNothing(string? label, string expectedCode)
    {
        // Arrange
        using HttpClient client = AdminClient();
        string? sentLabel = label is "too long" ? new string('a', 101) : label;

        // Act
        using HttpResponseMessage response =
            await client.PostAsync(ImportRoute, Form(CompanionZip.OfEveryFixture(), sentLabel));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe(expectedCode);
        (await ReadWholeCatalogAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_NoFile_ShouldAnswer400()
    {
        // Arrange
        using HttpClient client = AdminClient();
        using MultipartFormDataContent form = new() { { new StringContent(Label), "datasetLabel" } };

        // Act
        using HttpResponseMessage response = await client.PostAsync(ImportRoute, form);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe("Http.BadRequest");
    }

    [Fact]
    public async Task Import_BodyOverItsOwnLimit_ShouldAnswer413()
    {
        // Arrange
        await using WebApplicationFactory<Program> host = HostWith("CatalogImport:MaxUploadBytes", 1_000);
        using HttpClient client = AdminClient(host);

        // Act
        using HttpResponseMessage response = await client.PostAsync(ImportRoute, Form(CompanionZip.OfEveryFixture()));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await ReadErrorCodeAsync(response)).ShouldBe("Http.PayloadTooLarge");
        (await ReadWholeCatalogAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_BodyOverTheLimitOfTheTextImport_ShouldStillBeRead()
    {
        // Arrange: that setting is the form limit of every other endpoint.
        await using WebApplicationFactory<Program> host = HostWith("Import:MaxUploadBytes", 1_000);
        using HttpClient client = AdminClient(host);

        // Act
        CatalogImportSummary summary = await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        summary.PerKind.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Import_ShouldLeaveEveryTranslationAsItIsAndScheduleNoRebuild()
    {
        // Arrange: xmin moves on every write of a row, also on one that changes no value.
        const string rowsWithTheirVersion = "\"Translations\".xmin::text || ' '";
        await SeedRowsAsync(
            (BirdAndBabyFileId, 228870261, "The Bird and Baby", Removed: false),
            (BirdAndBabyFileId, 54354734, "Go there", Removed: true));
        List<string> before = await ReadRowsAsync("Translations", prefix: rowsWithTheirVersion);
        RecordingScheduler scheduler = new();
        await using WebApplicationFactory<Program> host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<ITranslationFileRebuildScheduler>(scheduler)));
        using HttpClient client = AdminClient(host);

        // Act
        await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        before.Count.ShouldBe(2);
        (await ReadRowsAsync("Translations", prefix: rowsWithTheirVersion)).ShouldBe(before);
        scheduler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Import_ShouldKeepTheSqlOfItsEntriesOutOfTheTraces()
    {
        // Arrange: for the real files that SQL has 44 million characters, and the collector refuses such a message.
        SqlOfTheTraces traces = new();
        await using WebApplicationFactory<Program> host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(traces))));
        using HttpClient client = AdminClient(host);

        // Act
        await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        traces.Statements.ShouldContain(sql => sql.Contains("LOCK TABLE"));
        traces.Statements.ShouldContain(sql => sql.Contains("DELETE FROM translation.\"CatalogEntries\""));
        traces.Statements.ShouldContain(sql => sql.Contains("count(*)") && sql.Contains("FROM translation.\"CatalogTextSlots\""));
        traces.Statements.ShouldContain(sql => sql.Contains("INSERT INTO translation.\"CompanionDatasets\""));
        traces.Statements.ShouldNotContain(sql => sql.Contains("INSERT INTO translation.\"CatalogEntries\""));
        traces.Statements.ShouldNotContain(sql => sql.Contains("INSERT INTO translation.\"CatalogTextSlots\""));
    }

    [Fact]
    public async Task Import_ShouldRecordWhoSentWhatAndNameNobodyInTheAnswer()
    {
        // Arrange
        using HttpClient client = AdminClient();
        DateTimeOffset before = DateTimeOffset.UtcNow.AddMilliseconds(-1);

        // Act
        using HttpResponseMessage response =
            await client.PostAsync(ImportRoute, Form(CompanionZip.OfFixtures(CompanionZip.Deeds, CompanionZip.DeedCategories, CompanionZip.DeedCategoryLabels), $"  {Label} "));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        CompanionDataset dataset = await dbContext.CompanionDatasets.AsNoTracking().SingleAsync();
        TranslatorId adminId = await dbContext.Translators
            .Where(translator => translator.IdentityId == IdentityId.FromValue(_adminSubject))
            .Select(translator => translator.Id)
            .SingleAsync();
        dataset.Label.Value.ShouldBe(Label);
        dataset.ImportedById.ShouldBe(adminId);
        dataset.ImportedAt.ShouldBeInRange(before, DateTimeOffset.UtcNow);
        dataset.PerKind.Select(counts => (counts.Kind.ToString(), counts.Entries, counts.Slots, counts.MatchedSlots, counts.DanglingSlots))
            .ShouldBe([("Deed", 4, 33, 0, 33)]);
        string answer = await response.Content.ReadAsStringAsync();
        answer.ShouldNotContain(adminId.Value.ToString());
        answer.ShouldNotContain(_adminSubject.ToString());
    }

    [Fact]
    public async Task Import_WhenTheLastSaveFails_ShouldKeepTheCatalogFromBefore()
    {
        // Arrange
        using HttpClient firstClient = AdminClient();
        await ImportAsync(firstClient, CompanionZip.OfEveryFixture());
        List<string> before = await ReadWholeCatalogAsync();
        OtherWriteBeforeTheRowIsSaved interceptor = new(
            SavesTheDataset, _ => throw new InvalidOperationException("The last save failed."));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host);

        // Act
        using HttpResponseMessage response =
            await client.PostAsync(ImportRoute, Form(CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1)))));

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await ReadWholeCatalogAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Import_WhenItBringsANewKind_ShouldLeaveFreshPlannerStatisticsOfBothTables()
    {
        // Arrange: the statistics know only quests. PostgreSQL counts its own clean-up apart from these numbers.
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfFixtures(CompanionZip.Quests, CompanionZip.QuestCategories, CompanionZip.QuestCategoryLabels));
        int entriesAnalyzed = await ReadAnalyzeCountAsync("CatalogEntries");
        int slotsAnalyzed = await ReadAnalyzeCountAsync("CatalogTextSlots");

        // Act
        await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert: once for all kinds, so its lock starts only after the last one (ADR-0086).
        (await ReadAnalyzeCountAsync("CatalogEntries"), await ReadAnalyzeCountAsync("CatalogTextSlots"))
            .ShouldBe((entriesAnalyzed + 1, slotsAnalyzed + 1));
        (await ReadEstimatedRowsAsync("CatalogEntries"), await ReadEstimatedRowsAsync("CatalogTextSlots"))
            .ShouldBe((12, 104));
        (await QueryAsync(
            """
            SELECT most_common_vals::text AS "Value" FROM pg_stats
            WHERE schemaname = 'translation' AND tablename = 'CatalogEntries' AND attname = 'Kind'
            """)).ShouldBe(["{Quest,Deed}"]);
    }

    [Fact]
    public async Task Import_WhenThePlannerStatisticsFail_ShouldKeepTheCatalogFromBefore()
    {
        // Arrange
        using HttpClient firstClient = AdminClient();
        await ImportAsync(firstClient, CompanionZip.OfEveryFixture());
        List<string> before = await ReadWholeCatalogAsync();
        FailTheAnalyze interceptor = new();
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host);

        // Act
        using HttpResponseMessage response =
            await client.PostAsync(ImportRoute, Form(CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1)))));

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await ReadWholeCatalogAsync()).ShouldBe(before);
    }

    [Fact]
    public async Task Import_WhenItFailsAfterItsStatistics_ShouldRefreshThemFromTheDataThatStayed()
    {
        // Arrange: PostgreSQL keeps the number of rows of a rolled-back ANALYZE.
        using HttpClient firstClient = AdminClient();
        await ImportAsync(firstClient, CompanionZip.OfEveryFixture());
        OtherWriteBeforeTheRowIsSaved interceptor = new(
            SavesTheDataset, _ => throw new InvalidOperationException("The last save failed."));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host);

        // Act
        using HttpResponseMessage response =
            await client.PostAsync(ImportRoute, Form(CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1)))));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await ReadEstimatedRowsAsync("CatalogEntries"), await ReadEstimatedRowsAsync("CatalogTextSlots"))
            .ShouldBe((12, 104));
    }

    [Fact]
    public async Task Import_WhenTheCallerLeavesAfterItsStatistics_ShouldStillRefreshThem()
    {
        // Arrange
        using HttpClient firstClient = AdminClient();
        await ImportAsync(firstClient, CompanionZip.OfEveryFixture());
        using CancellationTokenSource caller = new();
        OtherWriteBeforeTheRowIsSaved interceptor = new(
            SavesTheDataset,
            async requestAborted =>
            {
                await caller.CancelAsync();
                await Task.Delay(WaitLimit, requestAborted);
            });
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host);

        // Act
        await Should.ThrowAsync<OperationCanceledException>(() => client.PostAsync(
            ImportRoute, Form(CompanionZip.OfWithLists((CompanionZip.Quests, QuestsXml(count: 1)))), caller.Token));

        // Assert: the in-memory server ends the call only after the request is done. No wait here, because PostgreSQL's
        // own clean-up can repair the numbers in the meantime.
        (await ReadEstimatedRowsAsync("CatalogEntries"), await ReadEstimatedRowsAsync("CatalogTextSlots"))
            .ShouldBe((12, 104));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Import_WhenTheConnectionBreaksAtTheCommit_ShouldLandOnce(bool afterTheCommit, int commits)
    {
        // Arrange
        LoseTheFirstCommit interceptor = new(afterTheCommit, SavesTheDataset);
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host);

        // Act
        CatalogImportSummary summary = await ImportAsync(client, CompanionZip.OfEveryFixture());

        // Assert
        interceptor.Commits.ShouldBe(commits);
        summary.PerKind.Select(kind => (kind.Kind, kind.Entries, kind.Slots)).ShouldBe([("Quest", 8, 71), ("Deed", 4, 33)]);
        (await CountAsync("CatalogEntries"), await CountAsync("CatalogTextSlots"), await CountAsync("CompanionDatasets"))
            .ShouldBe((12, 104, 1));
    }

    [Fact]
    public async Task Import_WhenItsFirstCommitIsStillRunning_ShouldWaitForItAndLandOnce()
    {
        // Arrange: the connection breaks during the commit, and the server ends that commit only after the second
        // attempt has started. Another connection plays the server's side of the first attempt.
        await using NpgsqlConnection server = new(GetConnectionString());
        await server.OpenAsync();
        CommitThatRunsOn interceptor = new(server, () => WaitUntilALockWaitsAsync("RowExclusiveLock"));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = AdminClient(host);

        // Act
        Task<CatalogImportSummary> import = ImportAsync(client, CompanionZip.OfEveryFixture());
        await WaitUntilALockWaitsAsync("ShareRowExclusiveLock");
        await interceptor.FinishTheCommitAsync();
        await import;

        // Assert
        (await CountAsync("CompanionDatasets")).ShouldBe(1);
    }

    [Fact]
    public async Task Import_WhileAnotherOneIsNotDone_ShouldWaitForItAndThenReplaceItsData()
    {
        // Arrange: the other import holds the lock and has written a quest that this zip brings too. Without the
        // wait, the unique index refuses that quest here.
        await using NpgsqlConnection other = new(GetConnectionString());
        await other.OpenAsync();
        await using NpgsqlTransaction otherImport = await other.BeginTransactionAsync();
        await using NpgsqlCommand write = new(
            """
            LOCK TABLE translation."CompanionDatasets" IN SHARE ROW EXCLUSIVE MODE;
            INSERT INTO translation."CatalogEntries" ("Id", "Did", "Kind", "Name")
            VALUES (gen_random_uuid(), 1879048195, 'Quest', 'From the other import');
            """,
            other,
            otherImport);
        await write.ExecuteNonQueryAsync();
        using HttpClient client = AdminClient();

        // Act
        Task<CatalogImportSummary> import = ImportAsync(client, CompanionZip.OfEveryFixture());
        await WaitUntilALockWaitsAsync("ShareRowExclusiveLock");
        DateTimeOffset otherImportDoneAt = DateTimeOffset.UtcNow;
        await otherImport.CommitAsync();
        await import;

        // Assert
        (await CountAsync("CatalogEntries")).ShouldBe(12);
        (await ReadRowsAsync("CatalogEntries", "\"Name\" = 'From the other import'")).ShouldBeEmpty();
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        (await dbContext.CompanionDatasets.Select(dataset => dataset.ImportedAt).SingleAsync())
            .ShouldBeGreaterThanOrEqualTo(otherImportDoneAt);
    }

    [Theory]
    [InlineData("LOCK TABLE")]
    [InlineData("ANALYZE")]
    public async Task Import_ShouldGiveEveryWaitForALockFiveMinutes(string command)
    {
        // Arrange: another import or a VACUUM may take minutes, and a command ends after 30 seconds by default.
        CommandTimeoutRecorder recorder = new(command);
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(recorder);
        using HttpClient client = AdminClient(host);

        // Act
        await ImportAsync(client, CompanionZip.OfFixtures(CompanionZip.Deeds, CompanionZip.DeedCategories, CompanionZip.DeedCategoryLabels));

        // Assert
        recorder.Seconds.ShouldBe(300);
    }

    [Fact]
    public async Task Import_TwoAtTheSameTime_ShouldBothSucceedAndLeaveOneSetOfEntries()
    {
        // Arrange
        using HttpClient client = AdminClient();

        // Act
        CatalogImportSummary[] summaries = await Task.WhenAll(
            ImportAsync(client, CompanionZip.OfEveryFixture()),
            ImportAsync(client, CompanionZip.OfEveryFixture()));

        // Assert
        summaries.ShouldAllBe(summary => summary.PerKind.Sum(kind => kind.Entries) == 12);
        (await CountAsync("CatalogEntries"), await CountAsync("CompanionDatasets")).ShouldBe((12, 2));
    }

    [Fact]
    public async Task Import_AZoneThatAnotherImportJustBrought_ShouldNotCallItNew()
    {
        // Arrange: the other import holds the lock and has written a deed of the zone that this zip brings too.
        using HttpClient client = AdminClient();
        await ImportAsync(client, CompanionZip.OfEveryFixture());
        await using NpgsqlConnection other = new(GetConnectionString());
        await other.OpenAsync();
        await using NpgsqlTransaction otherImport = await other.BeginTransactionAsync();
        await using NpgsqlCommand write = new(
            """
            LOCK TABLE translation."CompanionDatasets" IN SHARE ROW EXCLUSIVE MODE;
            INSERT INTO translation."CatalogEntries" ("Id", "Did", "Kind", "Name", "Category")
            VALUES (gen_random_uuid(), 1879999999, 'Deed', 'From the other import', 'Newland: West');
            """,
            other,
            otherImport);
        await write.ExecuteNonQueryAsync();

        // Act
        Task<CatalogImportSummary> import =
            ImportAsync(client, ZipWithCategories(CompanionZip.Quests, "Shire", "Newland: East"));
        await WaitUntilALockWaitsAsync("ShareRowExclusiveLock");
        await otherImport.CommitAsync();
        CatalogImportSummary summary = await import;

        // Assert
        summary.Warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_WithoutToken_ShouldAnswer401()
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();

        // Act
        using HttpResponseMessage response = await client.PostAsync(ImportRoute, Form(CompanionZip.OfEveryFixture()));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(AuthConstants.Roles.Translator)]
    [InlineData(AuthConstants.Roles.Reviewer)]
    public async Task Import_WithARoleThatIsNotAdmin_ShouldAnswer403AndChangeNothing(string role)
    {
        // Arrange
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(role));

        // Act
        using HttpResponseMessage response = await client.PostAsync(ImportRoute, Form(CompanionZip.OfEveryFixture()));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ReadWholeCatalogAsync()).ShouldBeEmpty();
    }

    public ImportCatalogTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private string GetConnectionString()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>().Database.GetConnectionString()!;
    }

    private HttpClient AdminClient(WebApplicationFactory<Program>? host = null)
    {
        HttpClient client = (host ?? _factory).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin, subject: _adminSubject));
        return client;
    }

    private WebApplicationFactory<Program> HostWith(string setting, int value) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [setting] = value.ToString(CultureInfo.InvariantCulture)
            })));

    private static MultipartFormDataContent Form(byte[] file, string? label = Label)
    {
        MultipartFormDataContent form = new() { { new ByteArrayContent(file), "file", "companion.zip" } };
        if (label is not null)
        {
            form.Add(new StringContent(label), "datasetLabel");
        }

        return form;
    }

    private static async Task<CatalogImportSummary> ImportAsync(HttpClient client, byte[] zip)
    {
        using HttpResponseMessage response = await client.PostAsync(ImportRoute, Form(zip));
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<CatalogImportSummary>(JsonOptions))!;
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        return problem?.Extensions["errorCode"]?.ToString();
    }

    private static string QuestsXml(int count) =>
        $"<quests>{string.Concat(Enumerable.Range(0, count).Select(index =>
            $"""<quest id="{1879048192 + index}" name="Quest {index}" rawName="key:620756992:{index}"/>"""))}</quests>";

    /// <summary>One entry for each category. The number of a category in the list is its place here.</summary>
    private static byte[] ZipWithCategories(string dataFile, params string[] categories)
    {
        (string element, string list, string labels) = dataFile == CompanionZip.Quests
            ? ("quest", CompanionZip.QuestCategories, CompanionZip.QuestCategoryLabels)
            : ("deed", CompanionZip.DeedCategories, CompanionZip.DeedCategoryLabels);

        return CompanionZip.Of(
            (dataFile, $"<{element}s>{Repeat(index =>
                $"""<{element} id="{1879048192 + index}" name="Entry {index}" category="{index}" rawName="key:620756992:{index}"/>""")}</{element}s>"),
            (list, $"<enum>{Repeat(index => $"""<entry code="{index}" name="key:9:{index}"/>""")}</enum>"),
            (labels, $"<labels>{Repeat(index => $"""<label key="key:9:{index}" value="{categories[index - 1]}"/>""")}</labels>"));

        string Repeat(Func<int, string> element) => string.Concat(Enumerable.Range(1, categories.Length).Select(element));
    }

    private async Task SeedRowsAsync(params (int FileId, long GossipId, string Source, bool Removed)[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion version = GameVersion.Create(LotroNotationVersion.Create("50.4").Value, SeededAt, []).Value;
        dbContext.GameVersions.Add(version);

        foreach ((int fileId, long gossipId, string source, bool removed) in rows)
        {
            Translation row = Translation.Create(
                FragmentKey.Create(fileId, gossipId).Value,
                TranslationSource.Create(source, null, null).Value,
                version.Id,
                SeededAt).Value;
            if (removed)
            {
                row.MarkRemoved(version.Id, SeededAt);
            }

            dbContext.Translations.Add(row);
        }

        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    /// Waits until somebody stands in the queue for a lock of this mode on the table of the import records. An
    /// import asks for ShareRowExclusiveLock, a plain insert for RowExclusiveLock.
    /// </summary>
    private async Task WaitUntilALockWaitsAsync(string mode)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;
        while (await QueryAsync(
                   $"""
                   SELECT pid::text AS "Value" FROM pg_locks
                   WHERE relation = 'translation."CompanionDatasets"'::regclass AND mode = '{mode}' AND NOT granted
                   """) is [])
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException($"Nobody waited for a {mode} within {WaitLimit}.");
            }

            await Task.Delay(50);
        }
    }

    private async Task<int> CountAsync(string table) => (await ReadRowsAsync(table)).Count;

    /// <summary>How many times an ANALYZE command read the table. PostgreSQL's own clean-up does not count here.</summary>
    private async Task<int> ReadAnalyzeCountAsync(string table) =>
        int.Parse(
            (await QueryAsync(
                $"""
                 SELECT analyze_count::text AS "Value" FROM pg_stat_user_tables
                 WHERE schemaname = 'translation' AND relname = '{table}'
                 """)).Single(),
            CultureInfo.InvariantCulture);

    /// <summary>The number of rows that the query planner expects in the table.</summary>
    private async Task<int> ReadEstimatedRowsAsync(string table) =>
        int.Parse(
            (await QueryAsync(
                $"""SELECT reltuples::int::text AS "Value" FROM pg_class WHERE oid = 'translation."{table}"'::regclass"""))
            .Single(),
            CultureInfo.InvariantCulture);

    /// <summary>Every column of every row, the ids included.</summary>
    private async Task<List<string>> ReadWholeCatalogAsync() =>
    [
        .. await ReadRowsAsync("CatalogEntries"),
        .. await ReadRowsAsync("CatalogTextSlots"),
        .. await ReadRowsAsync("CompanionDatasets")
    ];

    private Task<List<string>> ReadRowsAsync(string table, string where = "TRUE", string prefix = "''") =>
        QueryAsync($"""SELECT {prefix} || "{table}"::text AS "Value" FROM translation."{table}" WHERE {where} ORDER BY "Id" """);

    /// <summary>One line per text slot, with the values of its entry. An import gives every row a new id.</summary>
    private Task<List<string>> ReadCatalogWithoutIdsAsync() =>
        QueryAsync(
            """
            SELECT concat_ws('|', entry."Kind", entry."Did", entry."Name", entry."Category", entry."Level",
                             slot."SortOrder", slot."Role", slot."ObjectiveIndex", slot."FileId", slot."GossipId") AS "Value"
            FROM translation."CatalogEntries" entry
            JOIN translation."CatalogTextSlots" slot ON slot."EntryId" = entry."Id"
            ORDER BY entry."Kind", entry."Did", slot."SortOrder"
            """);

    private async Task<List<string>> QueryAsync(string sql)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Database.SqlQueryRaw<string>(sql).ToListAsync();
    }

    // Only the last save and the commit see the record of the import: every group of entries clears the tracker.
    private static bool SavesTheDataset(DbContext context) =>
        context.ChangeTracker.Entries<CompanionDataset>().Any(entry => entry.State == EntityState.Added);

    /// <summary>
    /// For each save that adds entries: how many texts it adds, and how many entries of earlier saves the change
    /// tracker still holds.
    /// </summary>
    private sealed class SavedGroupsRecorder : SaveChangesInterceptor
    {
        public List<int> Texts { get; } = [];
        public List<int> LeftoverEntries { get; } = [];

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            List<EntityState> entries =
                [.. eventData.Context!.ChangeTracker.Entries<CatalogEntry>().Select(entry => entry.State)];
            if (entries.Contains(EntityState.Added))
            {
                Texts.Add(eventData.Context.ChangeTracker.Entries<CatalogTextSlot>()
                    .Count(slot => slot.State == EntityState.Added));
                LeftoverEntries.Add(entries.Count(state => state != EntityState.Added));
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>How long the database may take over a command that waits for a lock.</summary>
    private sealed class CommandTimeoutRecorder : DbCommandInterceptor
    {
        private readonly string _command;

        public int? Seconds { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(_command, StringComparison.Ordinal))
            {
                Seconds = command.CommandTimeout;
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public CommandTimeoutRecorder(string command)
        {
            _command = command;
        }
    }

    private sealed class FailTheAnalyze : DbCommandInterceptor
    {
        public bool Ran { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("ANALYZE", StringComparison.Ordinal))
            {
                Ran = true;
                throw new InvalidOperationException("The planner statistics failed.");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>
    /// Breaks the connection of the first commit, while that commit goes on at the server: another connection has
    /// the same import record in an open transaction, right behind the broken one in the queue for the table.
    /// </summary>
    private sealed class CommitThatRunsOn : DbTransactionInterceptor
    {
        private readonly NpgsqlConnection _server;
        private readonly Func<Task> _waitUntilTheInsertWaits;
        private NpgsqlTransaction? _transaction;
        private Task? _insert;

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            CompanionDataset? dataset = eventData.Context!.ChangeTracker.Entries<CompanionDataset>()
                .SingleOrDefault(entry => entry.State == EntityState.Added)?.Entity;
            if (dataset is null || _insert is not null)
            {
                return await base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
            }

            _transaction = await _server.BeginTransactionAsync(CancellationToken.None);
            NpgsqlCommand insert = new(
                """
                INSERT INTO translation."CompanionDatasets" ("Id", "Label", "ImportedAt", "ImportedById", "PerKind")
                VALUES (@id, @label, @importedAt, @importedById, '[]')
                """,
                _server,
                _transaction);
            insert.Parameters.AddWithValue("id", dataset.Id.Value);
            insert.Parameters.AddWithValue("label", dataset.Label.Value);
            insert.Parameters.AddWithValue("importedAt", dataset.ImportedAt);
            insert.Parameters.AddWithValue("importedById", dataset.ImportedById.Value);
            _insert = insert.ExecuteNonQueryAsync(CancellationToken.None);
            await _waitUntilTheInsertWaits();

            throw new NpgsqlException("The connection broke during the commit.", new TimeoutException());
        }

        public async Task FinishTheCommitAsync()
        {
            await _insert!;
            await _transaction!.CommitAsync();
        }

        public CommitThatRunsOn(NpgsqlConnection server, Func<Task> waitUntilTheInsertWaits)
        {
            _server = server;
            _waitUntilTheInsertWaits = waitUntilTheInsertWaits;
        }
    }

    private sealed class SqlOfTheTraces : BaseProcessor<Activity>
    {
        public ConcurrentQueue<string> Statements { get; } = [];

        public override void OnEnd(Activity data)
        {
            if (data.GetTagItem("db.query.text") is string sql)
            {
                Statements.Enqueue(sql);
            }
        }
    }

    private sealed class RecordingScheduler : ITranslationFileRebuildScheduler
    {
        public int Calls { get; private set; }

        public void Schedule(string language) => Calls++;
    }
}

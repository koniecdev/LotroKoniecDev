using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CompanionDatasetAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// What the database does with the catalog tables (ADR-0086).
/// </summary>
[Collection("TranslationApi")]
public sealed class CatalogPersistenceTests : IAsyncLifetime
{
    private const int JackdawDid = 1879487540;
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;

    public async Task InitializeAsync() =>
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"CatalogEntries\", translation.\"CompanionDatasets\", translation.\"Translators\" CASCADE;");

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task SaveEntries_SameDidUnderTwoKinds_ShouldKeepBoth()
    {
        // Arrange: in the game data this DID is a bird and an item (ADR-0086). Any two kinds prove the same rule.
        CatalogEntry quest = NewEntry(JackdawDid, CatalogKind.Quest);
        CatalogEntry deed = NewEntry(JackdawDid, CatalogKind.Deed);

        // Act
        await SaveAsync(quest, deed);

        // Assert
        List<CatalogEntryReadModel> stored = await ReadEntriesAsync();
        stored.Select(entry => (entry.Did, entry.Kind))
            .ShouldBe([(JackdawDid, "Deed"), (JackdawDid, "Quest")]);
    }

    [Fact]
    public async Task SaveEntries_SameDidAndKindTwice_ShouldBeRefused()
    {
        // Arrange
        await SaveAsync(NewEntry(JackdawDid, CatalogKind.Quest));

        // Act
        DbUpdateException refusal = await Should.ThrowAsync<DbUpdateException>(() => SaveAsync(NewEntry(JackdawDid, CatalogKind.Quest)));

        // Assert
        PostgresException violation = refusal.InnerException.ShouldBeOfType<PostgresException>();
        violation.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        violation.ConstraintName.ShouldBe("IX_CatalogEntries_Did_Kind");
    }

    [Fact]
    public async Task SaveEntry_WithEveryValueAndWithNone_ShouldReadTheSameBackThroughTheReadContext()
    {
        // Arrange
        CatalogEntry full = CatalogEntry.Create(
            CatalogEntryDid.Create(1879048439).Value,
            CatalogKind.Quest,
            CatalogEntryName.Create("The Bird and Baby").Value,
            CatalogEntryCategory.Create("Shire").Value,
            level: -2,
            [NewText(gossipId: 1)]).Value;
        CatalogEntry bare = CatalogEntry.Create(
            CatalogEntryDid.Create(1879048440).Value,
            CatalogKind.Quest,
            CatalogEntryName.Create("Mathoms").Value,
            category: null,
            level: null,
            [NewText(gossipId: 2)]).Value;

        // Act
        await SaveAsync(full, bare);

        // Assert
        List<CatalogEntryReadModel> stored = await ReadEntriesAsync();
        stored.ShouldBe(
        [
            new CatalogEntryReadModel(full.Id, 1879048439, "Quest", "The Bird and Baby", "Shire", -2),
            new CatalogEntryReadModel(bare.Id, 1879048440, "Quest", "Mathoms", null, null),
        ]);
    }

    [Fact]
    public async Task ReadEntries_KindThisReleaseDoesNotKnow_ShouldReadItAsText()
    {
        // Arrange: after a rollback, rows that a newer release imported are still there (ADR-0023).
        await SaveAsync(NewEntry(JackdawDid, CatalogKind.Quest));
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogEntries\" SET \"Kind\" = 'NewerKind';");

        // Act
        List<CatalogEntryReadModel> stored = await ReadEntriesAsync();

        // Assert
        stored.Select(entry => entry.Kind).ShouldBe(["NewerKind"]);
    }

    [Fact]
    public async Task SaveRows_EveryTextAtItsMaximumLength_ShouldFitTheColumns()
    {
        // Arrange: the value objects accept these lengths, so a shorter column would be a server error (ADR-0086).
        CatalogEntry entry = CatalogEntry.Create(
            CatalogEntryDid.Create(int.MaxValue).Value,
            CatalogKind.Quest,
            CatalogEntryName.Create(new string('ż', 256)).Value,
            CatalogEntryCategory.Create(new string('ż', 100)).Value,
            level: null,
            [
                new CatalogText(
                    CatalogTextRole.Create(new string('ż', 50)).Value,
                    ObjectiveIndex: null,
                    FragmentKey.Create(FileId, long.MaxValue).Value),
            ]).Value;
        Translator importer = NewTranslator();
        CompanionDataset dataset = CompanionDataset.Create(
            CompanionDatasetLabel.Create(new string('ż', 100)).Value,
            [CompanionKindCounts.Create(CatalogKind.Quest, entries: 1, slots: 1, matchedSlots: 1)],
            importer.Id,
            Now).Value;

        // Act
        await SaveAsync(importer, entry, dataset);

        // Assert
        using IServiceScope scope = _factory.Services.CreateScope();
        IApplicationReadDbContext dbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();
        (await dbContext.CatalogEntries.SingleAsync()).ShouldBe(new CatalogEntryReadModel(
            entry.Id, int.MaxValue, "Quest", new string('ż', 256), new string('ż', 100), null));
        (await dbContext.CatalogTextSlots.SingleAsync()).Role.ShouldBe(new string('ż', 50));
        (await dbContext.CompanionDatasets.SingleAsync()).Label.ShouldBe(new string('ż', 100));
    }

    [Fact]
    public async Task SaveEntry_WithTextsWeDoNotHave_ShouldKeepThem()
    {
        // Arrange: the Translations table is empty, so no row has these keys.
        CatalogEntry entry = NewEntry(
            1879048439, CatalogKind.Quest, NewText(gossipId: 54734612, objectiveIndex: 2), NewText(gossipId: 7));

        // Act
        await SaveAsync(entry);

        // Assert
        List<CatalogTextSlotReadModel> stored = await ReadSlotsAsync();
        stored.ShouldBe(
        [
            new CatalogTextSlotReadModel(entry.TextSlots[0].Id, entry.Id, "Objective", 2, 0, FileId, 54734612),
            new CatalogTextSlotReadModel(entry.TextSlots[1].Id, entry.Id, "Objective", null, 1, FileId, 7),
        ]);
    }

    [Fact]
    public async Task SaveEntries_OneTextObjectInThreePlaces_ShouldKeepItsKeyInEach()
    {
        // Arrange: entries share texts (spec 0008), and EF tracks an owned value by reference.
        CatalogText shared = NewText(gossipId: 54734612);
        CatalogEntry quest = NewEntry(1879048439, CatalogKind.Quest, shared, shared);
        CatalogEntry deed = NewEntry(1879048440, CatalogKind.Deed, shared);

        // Act
        await SaveAsync(quest, deed);

        // Assert
        List<CatalogTextSlotReadModel> stored = await ReadSlotsAsync();
        stored.Select(slot => (slot.FileId, slot.GossipId))
            .ShouldBe([(FileId, 54734612L), (FileId, 54734612L), (FileId, 54734612L)]);
    }

    [Fact]
    public async Task DeleteEntriesOfAKind_EntriesWithSlots_ShouldDeleteOnlyTheirSlots()
    {
        // Arrange: a set-based delete, as an import does, so it is the database that removes the slots.
        CatalogEntry quest = NewEntry(1879048439, CatalogKind.Quest, NewText(gossipId: 1), NewText(gossipId: 2));
        CatalogEntry deed = NewEntry(1879048440, CatalogKind.Deed, NewText(gossipId: 3));
        await SaveAsync(quest, deed);
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        // Act
        await dbContext.CatalogEntries.Where(entry => entry.Kind == CatalogKind.Quest).ExecuteDeleteAsync();

        // Assert
        List<CatalogEntryReadModel> storedEntries = await ReadEntriesAsync();
        storedEntries.Select(entry => entry.Id).ShouldBe([deed.Id]);
        List<CatalogTextSlotReadModel> storedSlots = await ReadSlotsAsync();
        storedSlots.Select(slot => slot.EntryId).ShouldBe([deed.Id]);
    }

    [Fact]
    public async Task SaveDataset_WithCountsForTwoKinds_ShouldReadThemBackThroughTheReadContext()
    {
        // Arrange
        Translator importer = NewTranslator();
        CompanionDataset dataset = NewDataset(importer);

        // Act
        await SaveAsync(importer, dataset);

        // Assert
        using IServiceScope scope = _factory.Services.CreateScope();
        IApplicationReadDbContext dbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();
        CompanionDatasetReadModel stored = await dbContext.CompanionDatasets.SingleAsync();
        stored.Id.ShouldBe(dataset.Id);
        stored.Label.ShouldBe("Update 50.4");
        stored.ImportedAt.ShouldBe(Now);
        stored.ImportedById.ShouldBe(importer.Id);
        stored.PerKind.ShouldBe(
        [
            new CompanionKindCountsReadModel { Kind = "Quest", Entries = 5, Slots = 40, MatchedSlots = 38, DanglingSlots = 2 },
            new CompanionKindCountsReadModel { Kind = "Deed", Entries = 3, Slots = 9, MatchedSlots = 9, DanglingSlots = 0 },
        ]);
    }

    [Fact]
    public async Task ReadDatasets_KindThisReleaseDoesNotKnow_ShouldReadItAsText()
    {
        // Arrange: after a rollback, rows that a newer release imported are still there (ADR-0023).
        Translator importer = NewTranslator();
        await SaveAsync(importer, NewDataset(importer));
        await _factory.ExecuteSqlAsync("""
            UPDATE translation."CompanionDatasets"
            SET "PerKind" = jsonb_set("PerKind", ARRAY['0', 'Kind'], '"NewerKind"');
            """);
        using IServiceScope scope = _factory.Services.CreateScope();
        IApplicationReadDbContext dbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();

        // Act
        CompanionDatasetReadModel stored = await dbContext.CompanionDatasets.SingleAsync();

        // Assert
        stored.PerKind.Select(counts => counts.Kind).ShouldBe(["NewerKind", "Deed"]);
    }

    [Fact]
    public async Task SaveDataset_WithCounts_ShouldStoreThemUnderTheAgreedKeys()
    {
        // Arrange: a renamed property would read old rows as zeros, and the migration guard does not see it (ADR-0086).
        Translator importer = NewTranslator();

        // Act
        await SaveAsync(importer, NewDataset(importer));

        // Assert
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        List<string> keys = await dbContext.Database.SqlQuery<string>($"""
            SELECT DISTINCT jsonb_object_keys(jsonb_array_elements("PerKind")) AS "Value"
            FROM translation."CompanionDatasets"
            """).ToListAsync();
        keys.ShouldBe(["Kind", "Entries", "Slots", "MatchedSlots", "DanglingSlots"], ignoreOrder: true);
    }

    [Fact]
    public async Task DeleteTranslator_WhoImportedADataset_ShouldBeRefused()
    {
        // Arrange
        Translator importer = NewTranslator();
        await SaveAsync(importer, NewDataset(importer));
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        // Act
        PostgresException refusal = await Should.ThrowAsync<PostgresException>(() => dbContext.Translators.ExecuteDeleteAsync());

        // Assert
        refusal.ConstraintName.ShouldBe("FK_CompanionDatasets_Translators_ImportedById");
    }

    public CatalogPersistenceTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static CatalogEntry NewEntry(int did, CatalogKind kind, params CatalogText[] texts) =>
        CatalogEntry.Create(
            CatalogEntryDid.Create(did).Value,
            kind,
            CatalogEntryName.Create("Jackdaw").Value,
            category: null,
            level: null,
            texts.Length is 0 ? [NewText(gossipId: 1)] : texts).Value;

    private static CatalogText NewText(long gossipId, int? objectiveIndex = null) =>
        new(CatalogTextRole.Create("Objective").Value, objectiveIndex, FragmentKey.Create(FileId, gossipId).Value);

    private static Translator NewTranslator() =>
        Translator.Create(IdentityId.Create(), DisplayName.Create("Import Admin").Value, email: null, Now).Value;

    private static CompanionDataset NewDataset(Translator importer) =>
        CompanionDataset.Create(
            CompanionDatasetLabel.Create("Update 50.4").Value,
            [
                CompanionKindCounts.Create(CatalogKind.Quest, entries: 5, slots: 40, matchedSlots: 38),
                CompanionKindCounts.Create(CatalogKind.Deed, entries: 3, slots: 9, matchedSlots: 9),
            ],
            importer.Id,
            Now).Value;

    private async Task SaveAsync(params object[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.AddRange(rows);
        await dbContext.SaveChangesAsync();
    }

    private async Task<List<CatalogEntryReadModel>> ReadEntriesAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IApplicationReadDbContext dbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();
        return await dbContext.CatalogEntries.OrderBy(entry => entry.Did).ThenBy(entry => entry.Kind).ToListAsync();
    }

    private async Task<List<CatalogTextSlotReadModel>> ReadSlotsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IApplicationReadDbContext dbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();
        return await dbContext.CatalogTextSlots.OrderBy(slot => slot.SortOrder).ToListAsync();
    }
}

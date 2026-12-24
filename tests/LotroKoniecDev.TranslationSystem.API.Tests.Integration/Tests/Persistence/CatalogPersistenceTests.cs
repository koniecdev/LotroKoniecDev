using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Catalog.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.Catalog;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.ReadModels.Catalog;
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
        // Arrange: a real case, the bird "Jackdaw" and the item "Jackdaw".
        CatalogEntry bird = NewEntry(JackdawDid, "bird");
        CatalogEntry item = NewEntry(JackdawDid, "item");

        // Act
        await SaveAsync(bird, item);

        // Assert
        List<CatalogEntryReadModel> stored = await ReadEntriesAsync();
        stored.Select(entry => (entry.Did, entry.Kind))
            .ShouldBe([(JackdawDid, "Bird"), (JackdawDid, "Item")]);
    }

    [Fact]
    public async Task SaveEntries_SameDidAndKindTwice_ShouldBeRefused()
    {
        // Arrange
        await SaveAsync(NewEntry(JackdawDid, "bird"));

        // Act
        DbUpdateException refusal = await Should.ThrowAsync<DbUpdateException>(() => SaveAsync(NewEntry(JackdawDid, "bird")));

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
            CatalogEntryDid.Create(1879048439).Value, CatalogKind.Create("quest").Value, "The Bird and Baby", "Shire", -2).Value;
        CatalogEntry bare = CatalogEntry.Create(
            CatalogEntryDid.Create(1879048440).Value, CatalogKind.Create("quest").Value, "Mathoms", null, null).Value;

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
    public async Task SaveRows_EveryTextAtItsMaximumLength_ShouldFitTheColumns()
    {
        // Arrange: Create accepts these lengths, so a shorter column would be a server error (ADR-0086).
        CatalogEntry entry = CatalogEntry.Create(
            CatalogEntryDid.Create(int.MaxValue).Value,
            CatalogKind.Create(new string('K', 50)).Value,
            new string('ż', 256),
            new string('ż', 100),
            level: null).Value;
        CatalogTextSlot slot = CatalogTextSlot.Create(
            entry.Id, new string('ż', 50), objectiveIndex: null, sortOrder: 0, FragmentKey.Create(FileId, long.MaxValue).Value).Value;
        Translator importer = NewTranslator();
        CompanionDataset dataset = CompanionDataset.Create(new string('ż', 100), [], importer.Id, Now).Value;

        // Act
        await SaveAsync(importer, entry, slot, dataset);

        // Assert
        using IServiceScope scope = _factory.Services.CreateScope();
        IApplicationReadDbContext dbContext = scope.ServiceProvider.GetRequiredService<IApplicationReadDbContext>();
        (await dbContext.CatalogEntries.SingleAsync()).ShouldBe(new CatalogEntryReadModel(
            entry.Id, int.MaxValue, new string('K', 50), new string('ż', 256), new string('ż', 100), null));
        (await dbContext.CatalogTextSlots.SingleAsync()).Role.ShouldBe(new string('ż', 50));
        (await dbContext.CompanionDatasets.SingleAsync()).Label.ShouldBe(new string('ż', 100));
    }

    [Fact]
    public async Task SaveSlot_WithATextWeDoNotHave_ShouldKeepIt()
    {
        // Arrange: the Translations table is empty, so no row has this key.
        CatalogEntry entry = NewEntry(1879048439, "quest");
        CatalogTextSlot slot = NewSlot(entry, sortOrder: 3, gossipId: 54734612, objectiveIndex: 2);

        // Act
        await SaveAsync(entry, slot);

        // Assert
        List<CatalogTextSlotReadModel> stored = await ReadSlotsAsync();
        stored.ShouldBe([new CatalogTextSlotReadModel(slot.Id, entry.Id, "Objective", 2, 3, FileId, 54734612)]);
    }

    [Fact]
    public async Task DeleteEntriesOfAKind_EntriesWithSlots_ShouldDeleteOnlyTheirSlots()
    {
        // Arrange: a set-based delete, as an import does, so it is the database that removes the slots.
        CatalogEntry quest = NewEntry(1879048439, "quest");
        CatalogEntry deed = NewEntry(1879048440, "deed");
        CatalogTextSlot deedSlot = NewSlot(deed, sortOrder: 0, gossipId: 3);
        await SaveAsync(quest, deed, NewSlot(quest, sortOrder: 0, gossipId: 1), NewSlot(quest, sortOrder: 1, gossipId: 2), deedSlot);
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        // Act
        await dbContext.CatalogEntries.Where(entry => entry.Kind == "Quest").ExecuteDeleteAsync();

        // Assert
        List<CatalogTextSlotReadModel> stored = await ReadSlotsAsync();
        stored.Select(slot => slot.Id).ShouldBe([deedSlot.Id]);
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

    private static CatalogEntry NewEntry(int did, string kind) =>
        CatalogEntry.Create(CatalogEntryDid.Create(did).Value, CatalogKind.Create(kind).Value, "Jackdaw", null, null).Value;

    private static CatalogTextSlot NewSlot(CatalogEntry entry, int sortOrder, long gossipId, int? objectiveIndex = null) =>
        CatalogTextSlot.Create(
            entry.Id, "Objective", objectiveIndex, sortOrder, FragmentKey.Create(FileId, gossipId).Value).Value;

    private static Translator NewTranslator() =>
        Translator.Create(IdentityId.Create(), DisplayName.Create("Import Admin").Value, email: null, Now).Value;

    private static CompanionDataset NewDataset(Translator importer) =>
        CompanionDataset.Create(
            "Update 50.4",
            [
                CompanionKindCounts.Create(CatalogKind.Create("quest").Value, entries: 5, slots: 40, matchedSlots: 38, danglingSlots: 2),
                CompanionKindCounts.Create(CatalogKind.Create("deed").Value, entries: 3, slots: 9, matchedSlots: 9, danglingSlots: 0),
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

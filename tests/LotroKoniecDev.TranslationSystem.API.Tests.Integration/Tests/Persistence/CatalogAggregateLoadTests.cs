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
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// A load through the write context brings the whole aggregate (ADR-0079 §1).
/// </summary>
[Collection("TranslationApi")]
public sealed class CatalogAggregateLoadTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;

    public async Task InitializeAsync() =>
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"CatalogEntries\", translation.\"CompanionDatasets\", translation.\"Translators\" CASCADE;");

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task LoadEntry_RowsStoredInAnotherOrder_ShouldBringItsTextsInTheirOrder()
    {
        // Arrange: an update moves each row to the end of the table, so the database returns the texts backwards.
        CatalogEntry entry = NewEntry(textCount: 12);
        await SaveAsync(entry);
        foreach (int sortOrder in Enumerable.Range(0, 12).Reverse())
        {
            await _factory.ExecuteSqlAsync(
                $"UPDATE translation.\"CatalogTextSlots\" SET \"Role\" = \"Role\" WHERE \"SortOrder\" = {sortOrder};");
        }

        // Act
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        CatalogEntry loaded = await dbContext.CatalogEntries.SingleAsync();

        // Assert
        loaded.Id.ShouldBe(entry.Id);
        loaded.Did.ShouldBe(entry.Did);
        loaded.Kind.ShouldBe(CatalogKind.Quest);
        loaded.Name.ShouldBe(entry.Name);
        loaded.Category.ShouldBe(entry.Category);
        loaded.Level.ShouldBe(-2);
        loaded.TextSlots.Select(Describe).ShouldBe(entry.TextSlots.Select(Describe));
        dbContext.ChangeTracker.HasChanges().ShouldBeFalse();
    }

    [Fact]
    public async Task LoadDataset_WithCountsForTwoKinds_ShouldBringThem()
    {
        // Arrange
        Translator importer =
            Translator.Create(IdentityId.Create(), DisplayName.Create("Import Admin").Value, email: null, Now).Value;
        CompanionDataset dataset = CompanionDataset.Create(
            CompanionDatasetLabel.Create("Update 50.4").Value,
            [
                CompanionKindCounts.Create(CatalogKind.Quest, entries: 5, slots: 40, matchedSlots: 38),
                CompanionKindCounts.Create(CatalogKind.Deed, entries: 3, slots: 9, matchedSlots: 9),
            ],
            importer.Id,
            Now).Value;
        await SaveAsync(importer, dataset);

        // Act
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        CompanionDataset loaded = await dbContext.CompanionDatasets.SingleAsync();

        // Assert
        loaded.Id.ShouldBe(dataset.Id);
        loaded.Label.ShouldBe(dataset.Label);
        loaded.PerKind.ShouldBe(dataset.PerKind);
        loaded.ImportedById.ShouldBe(importer.Id);
        loaded.ImportedAt.ShouldBe(Now);
        dbContext.ChangeTracker.HasChanges().ShouldBeFalse();
    }

    public CatalogAggregateLoadTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static CatalogEntry NewEntry(int textCount) =>
        CatalogEntry.Create(
            CatalogEntryDid.Create(1879048439).Value,
            CatalogKind.Quest,
            CatalogEntryName.Create("The Bird and Baby").Value,
            CatalogEntryCategory.Create("Shire").Value,
            level: -2,
            [.. Enumerable.Range(0, textCount).Select(index => new CatalogText(
                CatalogTextRole.Create($"Role{index}").Value,
                ObjectiveIndex: index % 2 is 0 ? null : index,
                FragmentKey.Create(620756992, 1000 - index).Value))]).Value;

    private static (CatalogTextSlotId, CatalogEntryId, string, int?, int, FragmentKey) Describe(CatalogTextSlot textSlot) =>
        (textSlot.Id, textSlot.EntryId, textSlot.Role.Value, textSlot.ObjectiveIndex, textSlot.SortOrder, textSlot.FragmentKey);

    private async Task SaveAsync(params object[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.AddRange(rows);
        await dbContext.SaveChangesAsync();
    }
}

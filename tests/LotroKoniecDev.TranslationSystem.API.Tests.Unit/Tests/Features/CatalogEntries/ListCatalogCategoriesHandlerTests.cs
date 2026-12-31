using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class ListCatalogCategoriesHandlerTests
{
    [Fact]
    public async Task Handle_EntriesOfTheCatalog_ShouldCountThemWithTheHeldProgress()
    {
        // Arrange: an entry with no category has no place, and a kind of a later ticket (#375) is not on the page.
        IApplicationReadDbContext catalog = CatalogProgressTestData.CatalogOf(
            ("Quest", 1, "Shire", [TranslationStatus.Approved, TranslationStatus.Draft]),
            ("Quest", 2, "Shire", [TranslationStatus.Untranslated]),
            ("Deed", 1, "Reputation", [TranslationStatus.Approved]),
            ("Quest", 3, null, [TranslationStatus.Approved]),
            ("Item", 1, "Shire", [TranslationStatus.Approved]));

        // Act
        Result<IReadOnlyList<CatalogCategoryGroupResponse>> result = await HandleAsync(catalog, catalog);

        // Assert
        result.Value.Select(group => (group.Group, group.Rows.Single().Name))
            .ShouldBe([(CatalogCategoryGroup.Zones, "Shire"), (CatalogCategoryGroup.Factions, "Reputation")]);
        result.Value[0].Rows[0].Kinds.ShouldBe(
            [new CatalogCategoryNumbersResponse("Quest", Category: null, Entries: 2, Approved: 1, TotalSlots: 3)]);
        result.Value[1].Rows[0].Kinds.ShouldBe(
            [new CatalogCategoryNumbersResponse("Deed", "Reputation", Entries: 1, Approved: 1, TotalSlots: 1)]);
    }

    [Fact]
    public async Task Handle_NamesNewerThanTheHeldProgress_ShouldShowTheNewNamesWithNoTexts()
    {
        // Arrange: this is the time between an import and the next count.
        IApplicationReadDbContext counted = CatalogProgressTestData.CatalogOf(("Quest", 1, "Shire", [TranslationStatus.Approved]));
        IApplicationReadDbContext imported = CatalogProgressTestData.CatalogOf(("Quest", 1, "Angmar", [TranslationStatus.Approved]));

        // Act
        Result<IReadOnlyList<CatalogCategoryGroupResponse>> result = await HandleAsync(imported, counted);

        // Assert
        CatalogCategoryRowResponse zone = result.Value.ShouldHaveSingleItem().Rows.ShouldHaveSingleItem();
        zone.Name.ShouldBe("Angmar");
        zone.Kinds.ShouldBe([new CatalogCategoryNumbersResponse("Quest", Category: null, Entries: 1, Approved: 0, TotalSlots: 0)]);
    }

    [Fact]
    public async Task Handle_AnImportThatLandsDuringTheFirstCount_ShouldShowTheNewNames()
    {
        // Arrange: the first page after a start waits for the count, and the import ends in that time.
        IApplicationReadDbContext before = CatalogProgressTestData.CatalogOf(("Quest", 1, "Shire", [TranslationStatus.Approved]));
        IApplicationReadDbContext after = CatalogProgressTestData.CatalogOf(("Quest", 1, "Angmar", [TranslationStatus.Approved]));
        DbSet<CatalogEntryReadModel> oldEntries = before.CatalogEntries;
        DbSet<CatalogEntryReadModel> newEntries = after.CatalogEntries;
        bool imported = false;
        IApplicationReadDbContext catalog = Substitute.For<IApplicationReadDbContext>();
        catalog.CatalogEntries.Returns(_ => imported ? newEntries : oldEntries);
        CatalogProgressSnapshot snapshot = CatalogProgressTestData.CreateSnapshot(() =>
        {
            imported = true;
            return before;
        });

        // Act
        Result<IReadOnlyList<CatalogCategoryGroupResponse>> result = await new ListCatalogCategories.Handler(catalog, snapshot)
            .Handle(new ListCatalogCategories.Query(), CancellationToken.None);

        // Assert
        result.Value.ShouldHaveSingleItem().Rows.ShouldHaveSingleItem().Name.ShouldBe("Angmar");
    }

    private static async Task<Result<IReadOnlyList<CatalogCategoryGroupResponse>>> HandleAsync(
        IApplicationReadDbContext catalog,
        IApplicationReadDbContext countedCatalog) =>
        await new ListCatalogCategories.Handler(catalog, CatalogProgressTestData.CreateSnapshot(() => countedCatalog))
            .Handle(new ListCatalogCategories.Query(), CancellationToken.None);
}

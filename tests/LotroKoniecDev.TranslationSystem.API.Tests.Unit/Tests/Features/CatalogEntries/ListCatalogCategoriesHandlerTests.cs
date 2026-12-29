using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.CatalogEntries;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.CatalogEntries;

public sealed class ListCatalogCategoriesHandlerTests
{
    /// <summary>
    /// Here and not in <c>ListCatalogCategoriesTests</c>, because PostgreSQL often sorts the rows of a
    /// <c>DISTINCT</c> on its own, so a missing sort does not show there.
    /// </summary>
    [Fact]
    public async Task Handle_CategoriesStoredOutOfOrder_ShouldReturnThemInAlphabeticalOrder()
    {
        // Arrange
        CatalogEntryReadModel[] entries =
        [
            .. new[] { "Shire", "Angmar", "Bree-land" }.Select((category, index) => new CatalogEntryReadModel(
                CatalogEntryId.Create(), 1879048192 + index, "Quest", "The Bird and Baby", category, Level: null))
        ];
        ListCatalogCategories.Handler handler = new(new FakeReadDbContext([], catalogEntries: entries));

        // Act
        Result<IReadOnlyList<string>> result = await handler.Handle(
            new ListCatalogCategories.Query(Kind: null), CancellationToken.None);

        // Assert
        result.Value.ShouldBe(["Angmar", "Bree-land", "Shire"]);
    }
}

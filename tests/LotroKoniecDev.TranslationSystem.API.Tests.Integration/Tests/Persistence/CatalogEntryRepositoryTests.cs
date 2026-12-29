using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

[Collection("TranslationApi")]
public sealed class CatalogEntryRepositoryTests
{
    private readonly TranslationSystemApiFactory _factory;

    [Fact]
    public void InsertRange_WithNullEntries_ShouldThrowArgumentNullException()
    {
        // Arrange
        using IServiceScope scope = _factory.Services.CreateScope();
        ICatalogEntryRepository repository = scope.ServiceProvider.GetRequiredService<ICatalogEntryRepository>();

        // Act
        ArgumentNullException exception = Should.Throw<ArgumentNullException>(() => repository.InsertRange(null!));

        // Assert
        exception.ParamName.ShouldBe("entries");
    }

    public CatalogEntryRepositoryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}

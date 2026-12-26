using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

[Collection("TranslationApi")]
public sealed class TranslationRepositoryTests
{
    private readonly TranslationSystemApiFactory _factory;

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GetUntranslatedPageAsync_WithAPageSizeBelowOne_ShouldThrow(int count)
    {
        // Arrange: an empty page tells the caller that no row is left, so a size of 0 must not look like that.
        using IServiceScope scope = _factory.Services.CreateScope();
        ITranslationRepository repository = scope.ServiceProvider.GetRequiredService<ITranslationRepository>();

        // Act
        Func<Task<IReadOnlyList<Translation>>> load = () =>
            repository.GetUntranslatedPageAsync(after: null, count, CancellationToken.None);

        // Assert
        (await load.ShouldThrowAsync<ArgumentOutOfRangeException>()).ParamName.ShouldBe("count");
    }

    public TranslationRepositoryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}

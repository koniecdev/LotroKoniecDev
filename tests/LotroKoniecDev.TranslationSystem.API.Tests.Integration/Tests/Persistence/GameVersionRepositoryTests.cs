using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

[Collection("TranslationApi")]
public sealed class GameVersionRepositoryTests
{
    private readonly TranslationSystemApiFactory _factory;

    [Fact]
    public async Task GetUnprocessedOlderThanAsync_WithNullVersion_ShouldThrowArgumentNullException()
    {
        // Arrange: no number is lower than null, so without the guard an import would supersede nothing and
        // say nothing.
        using IServiceScope scope = _factory.Services.CreateScope();
        IGameVersionRepository repository = scope.ServiceProvider.GetRequiredService<IGameVersionRepository>();

        // Act
        ArgumentNullException exception = await Should.ThrowAsync<ArgumentNullException>(
            () => repository.GetUnprocessedOlderThanAsync(null!, CancellationToken.None));

        // Assert
        exception.ParamName.ShouldBe("version");
    }

    public GameVersionRepositoryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}

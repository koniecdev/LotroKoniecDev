using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class CompanionDatasetIdTests
{
    [Fact]
    public void Create_WithEmptyGuid_ShouldThrowArgumentException()
    {
        // Act
        Action create = () => CompanionDatasetId.Create(Guid.Empty);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("id");
    }
}

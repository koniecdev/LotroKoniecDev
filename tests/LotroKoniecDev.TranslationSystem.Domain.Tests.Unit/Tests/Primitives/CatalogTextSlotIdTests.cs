using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class CatalogTextSlotIdTests
{
    [Fact]
    public void Create_WithEmptyGuid_ShouldThrowArgumentException()
    {
        // Act
        Action create = () => CatalogTextSlotId.Create(Guid.Empty);

        // Assert
        create.ShouldThrow<ArgumentException>().ParamName.ShouldBe("id");
    }
}

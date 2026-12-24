using LotroKoniecDev.TranslationSystem.Persistence.Catalog;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Catalog;

public sealed class CompanionKindCountsTests
{
    [Fact]
    public void Create_NullKind_ShouldThrow()
    {
        // Act
        Action create = () => CompanionKindCounts.Create(null!, entries: 5, slots: 40, matchedSlots: 38, danglingSlots: 2);

        // Assert
        create.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("kind");
    }
}

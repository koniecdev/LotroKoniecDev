using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing.Companion;

public sealed class CompanionCategoryListResultTests
{
    [Fact]
    public void Rejected_WithNoErrors_ShouldThrow()
    {
        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => CompanionCategoryListResult.Rejected([]));
    }
}

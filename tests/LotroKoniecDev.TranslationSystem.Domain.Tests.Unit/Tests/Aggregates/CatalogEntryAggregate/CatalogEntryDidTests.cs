using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogEntryDidTests
{
    [Theory]
    [InlineData(1879048192)]
    [InlineData(1879048193)]
    [InlineData(1895825408)]
    [InlineData(int.MaxValue)]
    public void Create_InsideTheAcceptedRange_ShouldSucceed(int value)
    {
        // Act: 1895825408 is the first id above the 0x70 band, which the range takes in on purpose (ADR-0086).
        Result<CatalogEntryDid> result = CatalogEntryDid.Create(value);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe(value);
    }

    [Theory]
    [InlineData(1879048191)]
    [InlineData(620756992)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Create_BelowTheAcceptedRange_ShouldFail(int value)
    {
        // Act
        Result<CatalogEntryDid> result = CatalogEntryDid.Create(value);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CatalogEntry.Did.OutsideAllowedRange");
        result.Error.Message.ShouldBe("The DID must be a number from 1879048192 to 2147483647.");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Equality_SameValue_ShouldBeEqual()
    {
        // Act
        CatalogEntryDid first = CatalogEntryDid.Create(1879048193).Value;
        CatalogEntryDid second = CatalogEntryDid.Create(1879048193).Value;

        // Assert
        first.ShouldBe(second);
        first.GetHashCode().ShouldBe(second.GetHashCode());
    }

    [Fact]
    public void Equality_AnotherValue_ShouldNotBeEqual()
    {
        // Act
        CatalogEntryDid first = CatalogEntryDid.Create(1879048193).Value;
        CatalogEntryDid second = CatalogEntryDid.Create(1879048194).Value;

        // Assert
        first.ShouldNotBe(second);
    }
}

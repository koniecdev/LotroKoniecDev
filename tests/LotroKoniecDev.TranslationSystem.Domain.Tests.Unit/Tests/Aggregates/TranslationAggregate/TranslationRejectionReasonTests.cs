using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.TranslationAggregate;

public sealed class TranslationRejectionReasonTests
{
    [Theory]
    [InlineData("Ustalony termin to „Elf wysokiego rodu”.", "Ustalony termin to „Elf wysokiego rodu”.")]
    [InlineData("  Literówka \r\n", "Literówka")]
    [InlineData("Pierwsza\r\nDruga\rTrzecia\nCzwarta", "Pierwsza\nDruga\nTrzecia\nCzwarta")]
    [InlineData("Dwa\u2028słowa\0", "Dwa słowa")]
    public void Create_UsableReason_ShouldStoreItCleaned(string typed, string stored)
    {
        // Act
        Result<TranslationRejectionReason> result = TranslationRejectionReason.Create(typed);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe(stored);
        result.Value.ToString().ShouldBe(stored);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    [InlineData("\0")]
    public void Create_BlankReason_ShouldFail(string? blank)
    {
        // Act
        Result<TranslationRejectionReason> result = TranslationRejectionReason.Create(blank);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationProposalEntity.RejectionReasonProperty.NullOrEmpty);
        result.Error.Code.ShouldBe("TranslationProposalEntity.RejectionReason.NullOrEmpty");
    }

    [Fact]
    public void Create_ReasonAtTheLimit_ShouldSucceed()
    {
        // Arrange: a browser counts a line break as one character and posts it as two.
        string atLimit = new string('ż', TranslationRejectionLimits.MaxReasonLength - 2) + "\r\na";

        // Act
        Result<TranslationRejectionReason> result = TranslationRejectionReason.Create(atLimit);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.Length.ShouldBe(1000);
    }

    [Fact]
    public void Create_ReasonOverTheLimit_ShouldFail()
    {
        // Arrange
        string tooLong = new('ż', TranslationRejectionLimits.MaxReasonLength + 1);

        // Act
        Result<TranslationRejectionReason> result = TranslationRejectionReason.Create(tooLong);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationProposalEntity.RejectionReasonProperty.LongerThanAllowed);
        result.Error.Code.ShouldBe("TranslationProposalEntity.RejectionReason.LongerThanAllowed");
    }
}

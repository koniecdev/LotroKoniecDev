using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationProposalAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.TranslationProposalAggregate;

public sealed class TranslationProposalTextTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n")]
    public void Create_BlankText_ShouldFail(string blank)
    {
        // Act
        Result<TranslationProposalText> result = TranslationProposalText.Create(blank);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationProposalEntity.TextProperty.NullOrEmpty);
    }

    [Fact]
    public void Create_TextAtTheDatLimit_ShouldSucceed()
    {
        // Arrange
        string atLimit = new('ż', DatFormatConstants.MaxTranslatedTextLength);

        // Act
        Result<TranslationProposalText> result = TranslationProposalText.Create(atLimit);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe(atLimit);
    }

    [Fact]
    public void Create_TextLongerThanTheDatAllows_ShouldFail()
    {
        // Arrange
        string tooLong = new('ż', DatFormatConstants.MaxTranslatedTextLength + 1);

        // Act
        Result<TranslationProposalText> result = TranslationProposalText.Create(tooLong);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.TranslationProposalEntity.TextProperty.LongerThanAllowed);
    }

    [Fact]
    public void Create_TextWithSurroundingSpaces_ShouldKeepItAsSent()
    {
        // Act: the slip checker warns about spaces; the value object never changes the text.
        Result<TranslationProposalText> result = TranslationProposalText.Create(" Witaj ");

        // Assert
        result.Value.Value.ShouldBe(" Witaj ");
    }
}

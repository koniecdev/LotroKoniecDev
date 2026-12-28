using FluentValidation.Results;
using LotroKoniecDev.TranslationSystem.API.Features.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Glossary;

public sealed class UpdateGlossaryEntryValidatorTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_AVersionBelowOne_ShouldBeRefused(int version)
    {
        // Arrange: the first version of an entry is 1, and a body with no version binds to 0.
        UpdateGlossaryEntry.Command command = new(
            GlossaryEntryId.Create(), "Shirriff", "Szeryf", Note: null, OtherPolishForms: [], WarnsWhenMissing: true, version);

        // Act
        ValidationResult result = new UpdateGlossaryEntry.Validator().Validate(command);

        // Assert
        result.Errors.ShouldHaveSingleItem().ErrorMessage.ShouldBe("The version of the glossary entry is required.");
    }
}

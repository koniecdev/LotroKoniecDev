using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryPolishTermTests
{
    [Fact]
    public void Create_UsableTerm_ShouldKeepItOnOneLine()
    {
        // Act
        Result<GlossaryPolishTerm> result = GlossaryPolishTerm.Create(" Zakon \n O\u200Bka ");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Zakon Oka");
        result.Value.ToString().ShouldBe("Zakon Oka");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    [InlineData("\0")]
    [InlineData("\u200B")]
    public void Create_Blank_ShouldFail(string? value)
    {
        // Act
        Result<GlossaryPolishTerm> result = GlossaryPolishTerm.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.PolishTerm.NullOrEmpty");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("…")]
    public void Create_WithNoLetterOrDigit_ShouldFail(string value)
    {
        // Act
        Result<GlossaryPolishTerm> result = GlossaryPolishTerm.Create(value);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.PolishTerm.NoLetterOrDigit");
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void Create_AtTheMaxLength_ShouldTakeItAndRefuseOneMore(int length, bool succeeds)
    {
        // Act
        Result<GlossaryPolishTerm> result = GlossaryPolishTerm.Create(new string('ż', length));

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        result.Error.Code.ShouldBe(succeeds ? string.Empty : "GlossaryEntry.PolishTerm.LongerThanAllowed");
    }
}

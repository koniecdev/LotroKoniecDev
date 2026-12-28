using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryEnglishTermTests
{
    [Theory]
    [InlineData(" Order  of\nthe Eye ", "Order of the Eye")]
    [InlineData("Order\0 of the Eye", "Order of the Eye")]
    [InlineData("… Trainer", "… Trainer")]
    [InlineData("... Trainer", "… Trainer")]
    [InlineData("Hunter’s Lodge", "Hunter's Lodge")]
    [InlineData(@"\qHunter\q", "Hunter")]
    [InlineData("\uFEFFShirriff\u200B", "Shirriff")]
    public void Create_UsableTerm_ShouldKeepItOnOneLineInTheSignsOfTheGame(string value, string expected)
    {
        // Act
        Result<GlossaryEnglishTerm> result = GlossaryEnglishTerm.Create(value);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe(expected);
        result.Value.ToString().ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\0")]
    [InlineData("\u200B")]
    public void Create_Blank_ShouldFail(string? value)
    {
        // Act
        Result<GlossaryEnglishTerm> result = GlossaryEnglishTerm.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.EnglishTerm.NullOrEmpty");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Theory]
    [InlineData("…")]
    [InlineData("… …")]
    [InlineData("—")]
    [InlineData("...")]
    [InlineData(@"\q")]
    public void Create_WithNoLetterOrDigit_ShouldFail(string value)
    {
        // Act
        Result<GlossaryEnglishTerm> result = GlossaryEnglishTerm.Create(value);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.EnglishTerm.NoLetterOrDigit");
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void Create_AtTheMaxLength_ShouldTakeItAndRefuseOneMore(int length, bool succeeds)
    {
        // Act: the spaces around it do not count.
        Result<GlossaryEnglishTerm> result = GlossaryEnglishTerm.Create($" {new string('a', length)} ");

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        result.Error.Code.ShouldBe(succeeds ? string.Empty : "GlossaryEntry.EnglishTerm.LongerThanAllowed");
    }

    [Theory]
    [InlineData(99, true)]
    [InlineData(100, false)]
    public void Create_AtTheMaxLengthWithThreeDots_ShouldCountTheTermAsItIsStored(int letters, bool succeeds)
    {
        // Act: the three dots are stored as one sign.
        Result<GlossaryEnglishTerm> result = GlossaryEnglishTerm.Create($"...{new string('a', letters)}");

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        result.Error.Code.ShouldBe(succeeds ? string.Empty : "GlossaryEntry.EnglishTerm.LongerThanAllowed");
    }
}

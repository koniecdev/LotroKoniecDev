using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryOtherPolishFormsTests
{
    [Fact]
    public void Create_WithForms_ShouldCleanThemAndKeepEachOnce()
    {
        // Act
        Result<GlossaryOtherPolishForms> result =
            GlossaryOtherPolishForms.Create([" Gry  Potworem", "Grze\nPotworem", "Gry Potworem\u200B"]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Forms.ShouldBe(["Gry Potworem", "Grze Potworem"]);
        result.Value.Value.ShouldBe("Gry Potworem\nGrze Potworem");
    }

    [Fact]
    public void Create_WithNoForm_ShouldBeEmpty()
    {
        // Act
        Result<GlossaryOtherPolishForms> result = GlossaryOtherPolishForms.Create([]);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Forms.ShouldBeEmpty();
        result.Value.Value.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("-")]
    [InlineData("…")]
    [InlineData("")]
    public void Create_WithAFormThatHasNoLetterOrDigit_ShouldFail(string form)
    {
        // Act
        Result<GlossaryOtherPolishForms> result = GlossaryOtherPolishForms.Create(["Szeryfka", form]);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.OtherPolishForms.NoLetterOrDigit");
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void Create_AtTheMostForms_ShouldTakeThemAndRefuseOneMore(int count, bool succeeds)
    {
        // Act
        Result<GlossaryOtherPolishForms> result =
            GlossaryOtherPolishForms.Create(Enumerable.Range(0, count).Select(number => $"forma {number}"));

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        result.Error.Code.ShouldBe(succeeds ? string.Empty : "GlossaryEntry.OtherPolishForms.TooMany");
    }

    [Fact]
    public void Create_AVeryLongList_ShouldReadNoFormAfterTheFirstOneOverTheLimit()
    {
        // Arrange
        int read = 0;
        IEnumerable<string> forms = Enumerable.Range(0, 1000).Select(number =>
        {
            read++;
            return $"forma {number}";
        });

        // Act
        Result<GlossaryOtherPolishForms> result = GlossaryOtherPolishForms.Create(forms);

        // Assert
        result.IsFailure.ShouldBeTrue();
        read.ShouldBe(21);
    }

    [Fact]
    public void Create_TheMostFormsAndOneOfThemTwice_ShouldTakeThem()
    {
        // Act: a form that is there twice counts once.
        Result<GlossaryOtherPolishForms> result = GlossaryOtherPolishForms.Create(
            Enumerable.Range(0, 20).Select(number => $"forma {number}").Append("forma 0"));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Forms.Count.ShouldBe(20);
    }

    [Fact]
    public void Create_OneFormOverTheLimitAfterARepeatedOne_ShouldRefuseTheList()
    {
        // Act: the repeated form must not hide that the last one is over the limit.
        Result<GlossaryOtherPolishForms> result = GlossaryOtherPolishForms.Create(
            Enumerable.Range(0, 21).Select(number => $"forma {number}").Prepend("forma 0"));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.OtherPolishForms.TooMany");
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void Create_AFormAtTheMaxLength_ShouldTakeItAndRefuseOneMore(int length, bool succeeds)
    {
        // Act
        Result<GlossaryOtherPolishForms> result = GlossaryOtherPolishForms.Create([new string('a', length)]);

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        result.Error.Code.ShouldBe(succeeds ? string.Empty : "GlossaryEntry.OtherPolishForms.LongerThanAllowed");
    }

    [Fact]
    public void Create_TheMostFormsOfTheMaxLength_ShouldFitTheColumn()
    {
        // Act
        Result<GlossaryOtherPolishForms> result = GlossaryOtherPolishForms.Create(
            Enumerable.Range(0, 20).Select(number => $"{number:D2}{new string('a', 98)}"));

        // Assert
        result.Value.Value.Length.ShouldBe(GlossaryOtherPolishForms.MaxLength);
    }
}

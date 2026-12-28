using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryEntryTextTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n")]
    [InlineData("\0")]
    [InlineData("\u200B")]
    public void Create_WithABlankNote_ShouldHaveNoNote(string? note)
    {
        // Act
        Result<GlossaryEntryText> result = GlossaryEntryText.Create("Shirriff", "Szeryf", note, [], warnsWhenMissing: true);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Note.ShouldBeNull();
    }

    [Theory]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void Create_ANoteAtTheMaxLength_ShouldTakeItAndRefuseOneMore(int length, bool succeeds)
    {
        // Act
        Result<GlossaryEntryText> result =
            GlossaryEntryText.Create("Shirriff", "Szeryf", new string('a', length), [], warnsWhenMissing: true);

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        result.Error.Code.ShouldBe(succeeds ? string.Empty : "GlossaryEntry.Note.LongerThanAllowed");
    }

    [Theory]
    [InlineData("", "Szeryf", "Szeryfka", "GlossaryEntry.EnglishTerm.NullOrEmpty")]
    [InlineData("Shirriff", "", "Szeryfka", "GlossaryEntry.PolishTerm.NullOrEmpty")]
    [InlineData("Shirriff", "Szeryf", "-", "GlossaryEntry.OtherPolishForms.NoLetterOrDigit")]
    public void Create_WithABadPart_ShouldFailWithTheErrorOfThatPart(
        string englishTerm, string polishTerm, string otherForm, string expectedCode)
    {
        // Act
        Result<GlossaryEntryText> result =
            GlossaryEntryText.Create(englishTerm, polishTerm, note: null, [otherForm], warnsWhenMissing: true);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(expectedCode);
    }

    [Fact]
    public void Equality_ShouldLookAtEveryPart()
    {
        // Arrange
        GlossaryEntryText text = Text();

        // Assert
        Text().ShouldBe(text);
        Text().GetHashCode().ShouldBe(text.GetHashCode());
        Text(englishTerm: "Shirriffs").ShouldNotBe(text);
        Text(polishTerm: "szeryf").ShouldNotBe(text);
        Text(note: null).ShouldNotBe(text);
        Text(otherForm: "Szeryfki").ShouldNotBe(text);
        Text(warnsWhenMissing: false).ShouldNotBe(text);
    }

    private static GlossaryEntryText Text(
        string englishTerm = "Shirriff",
        string polishTerm = "Szeryf",
        string? note = "strażnik porządku",
        string otherForm = "Szeryfka",
        bool warnsWhenMissing = true) =>
        GlossaryEntryText.Create(englishTerm, polishTerm, note, [otherForm], warnsWhenMissing).Value;
}

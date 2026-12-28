using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class GlossaryTermTextTests
{
    [Theory]
    [InlineData("Shirriff", "Shirriff")]
    [InlineData(@"Welcome!\nHunter", "Welcome! Hunter")]
    [InlineData(@"\qHunter\q", "Hunter")]
    [InlineData("Order of\r\nthe  Eye\t", "Order of the Eye")]
    [InlineData("", "")]
    [InlineData(@"\n\n", "")]
    public void Flatten_TypedSignsAndWhiteSpace_ShouldBecomeOneSpace(string text, string expected)
    {
        // Act
        string flat = GlossaryTermText.Flatten(text);

        // Assert
        flat.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Hunter’s Pond", "Hunter's Pond")]
    [InlineData("Wait... what?", "Wait… what?")]
    [InlineData("Slay <--DO_NOT_TOUCH!--> Wolves", "Slay … Wolves")]
    [InlineData("Shir\u00ADriff\u200B", "Shirriff")]
    [InlineData("\uFEFFWait.\u2060.. what?", "Wait… what?")]
    public void Flatten_ASignWithTwoForms_ShouldGetOneOfThem(string text, string expected)
    {
        // Act
        string flat = GlossaryTermText.Flatten(text);

        // Assert
        flat.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Shirriff", "shirriff")]
    [InlineData("… Trainer", "trainer")]
    [InlineData("Critter …", "critter")]
    [InlineData("… of the …", "of the")]
    [InlineData("…", "")]
    [InlineData("Book … 4", "book … 4")]
    [InlineData("Trainer ...", "trainer")]
    [InlineData("...Trainer", "trainer")]
    [InlineData("Hunter’s Pond", "hunter's pond")]
    [InlineData(@"\qHunter\q", "hunter")]
    [InlineData(@"\n", "")]
    public void LiteralOf_ATerm_ShouldLeaveOutTheOuterPatternSignsAndIgnoreLetterCase(string term, string expected)
    {
        // Act
        string literal = GlossaryTermText.LiteralOf(term);

        // Assert
        literal.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Szeryf", true)]
    [InlineData("7", true)]
    [InlineData("ł", true)]
    [InlineData("-", false)]
    [InlineData("… —", false)]
    [InlineData(@"\q\n", false)]
    [InlineData("<--DO_NOT_TOUCH!-->", false)]
    [InlineData(@"\qSzeryf\q", true)]
    [InlineData("", false)]
    public void HasWord_ShouldAskForALetterOrADigit(string text, bool expected)
    {
        // Act
        bool hasWord = GlossaryTermText.HasWord(text);

        // Assert
        hasWord.ShouldBe(expected);
    }
}

using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class UnsupportedCharactersTests
{
    [Theory]
    [InlineData("\0Cześć", "Cześć")]
    [InlineData("Cze\u0007ść", "Cześć")]
    [InlineData("Cześć\u001B wam", "Cześć wam")]
    [InlineData("Cześć\u007F", "Cześć")]
    [InlineData("Cześć\u009F", "Cześć")]
    [InlineData("\u0007\u001B\0", "")]
    public void RemoveFrom_AControlCharacter_ShouldRemoveItAndKeepTheRest(string text, string expected)
    {
        // Act
        string cleaned = UnsupportedCharacters.RemoveFrom(text);

        // Assert
        cleaned.ShouldBe(expected);
    }

    [Theory]
    [InlineData("Idź\u000Bdo domu", "Idź do domu")]
    [InlineData("Idź\u000Cdo domu", "Idź do domu")]
    [InlineData("Idź\u0085do domu", "Idź do domu")]
    [InlineData("Idź\u2028do domu", "Idź do domu")]
    [InlineData("Idź\u2029do domu", "Idź do domu")]
    public void RemoveFrom_ACharacterThatBreaksALine_ShouldPutASpaceSoTheWordsStayApart(string text, string expected)
    {
        // Act
        string cleaned = UnsupportedCharacters.RemoveFrom(text);

        // Assert
        cleaned.ShouldBe(expected);
    }

    [Fact]
    public void RemoveFrom_TheHyphenOfAPasteFromWord_ShouldBecomeAHyphen()
    {
        // Act
        string cleaned = UnsupportedCharacters.RemoveFrom("biało\u001Eczerwony");

        // Assert
        cleaned.ShouldBe("biało-czerwony");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Zażółć gęślą jaźń")]
    [InlineData("Cześć\twam\r\n")]
    [InlineData("Cześć\u00A0wam\u200B\u202E\uFEFF")]
    [InlineData("😀")]
    public void RemoveFrom_AnyOtherText_ShouldKeepItAsTyped(string text)
    {
        // Act
        string cleaned = UnsupportedCharacters.RemoveFrom(text);

        // Assert
        cleaned.ShouldBe(text);
    }

    [Fact]
    public void RemoveFrom_Null_ShouldStayNull()
    {
        // Act: a request body can carry no text, and the validator answers that one.
        string? cleaned = UnsupportedCharacters.RemoveFrom(null);

        // Assert
        cleaned.ShouldBeNull();
    }

    [Theory]
    [InlineData("Cześć", false)]
    [InlineData("Cześć\twam\r\n", false)]
    [InlineData("", false)]
    [InlineData("Cześć\u0007", true)]
    [InlineData("\u2028", true)]
    public void AreIn_ShouldTellWhetherTheTextHoldsOne(string text, bool expected)
    {
        // Act
        bool found = UnsupportedCharacters.AreIn(text);

        // Assert
        found.ShouldBe(expected);
    }
}

using LotroKoniecDev.TranslationSystem.Primitives.Texts;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class OneLineTextTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData(" ", "")]
    [InlineData("\r\n\t ", "")]
    [InlineData("Bree", "Bree")]
    [InlineData("  Order  of\r\n\tthe Eye \n", "Order of the Eye")]
    [InlineData("a\u00A0b\u2003c", "a b c")]
    [InlineData("a b", "a b")]
    public void From_AnyWhiteSpace_ShouldLeaveOneSpaceBetweenWordsAndNoneAround(string text, string expected)
    {
        // Act
        string line = OneLineText.From(text);

        // Assert
        line.ShouldBe(expected);
    }

    [Fact]
    public void From_ALongTextOfShortWords_ShouldNotTakeMemoryForEveryWord()
    {
        // Arrange: a value object checks the length only after this, so the text can be as long as a request.
        const int words = 500_000;
        string text = string.Concat(Enumerable.Repeat("a ", words));
        OneLineText.From(text);
        long before = GC.GetAllocatedBytesForCurrentThread();

        // Act
        string line = OneLineText.From(text);

        // Assert
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        line.Length.ShouldBe(2 * words - 1);
        allocated.ShouldBeLessThan(5L * sizeof(char) * text.Length);
    }
}

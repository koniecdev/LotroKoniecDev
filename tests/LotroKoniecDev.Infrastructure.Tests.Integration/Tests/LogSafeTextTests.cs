using LotroKoniecDev.Infrastructure.GameSearch;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>The rule that keeps a value from Steam's files or a folder name from forging a line in the game search's log (#1682).</summary>
public sealed class LogSafeTextTests
{
    [Theory]
    [InlineData('\n')]
    [InlineData('\r')]
    [InlineData('\t')]
    [InlineData('\0')]
    [InlineData('\u001B')]
    [InlineData('\u007F')]
    [InlineData('\u0085')]
    [InlineData('\u2028')]
    [InlineData('\u2029')]
    public void CanBreakALine_ALineBreakOrAControlCharacter_IsTrue(char character)
    {
        // Act
        bool canBreak = LogSafeText.CanBreakALine(character);

        // Assert
        canBreak.ShouldBeTrue();
    }

    [Theory]
    [InlineData('a')]
    [InlineData('ł')]
    [InlineData(' ')]
    [InlineData('\u00A0')]
    [InlineData('\\')]
    [InlineData(':')]
    public void CanBreakALine_AnOrdinaryCharacter_IsFalse(char character)
    {
        // Act
        bool canBreak = LogSafeText.CanBreakALine(character);

        // Assert
        canBreak.ShouldBeFalse();
    }

    [Fact]
    public void Printable_EachCharacterThatCanBreakALine_IsReplaced()
    {
        // Act
        string printed = LogSafeText.Printable("a\nb\u2028c\u0085d\u001Be\u2029f");

        // Assert
        printed.ShouldBe("a?b?c?d?e?f");
    }

    [Fact]
    public void Printable_AValueAtTheCap_IsKeptWhole()
    {
        // Arrange
        string value = new('a', LogSafeText.MaxPrintedLength);

        // Act
        string printed = LogSafeText.Printable(value);

        // Assert
        printed.ShouldBe(value);
    }

    [Fact]
    public void Printable_AValueOverTheCap_IsCutAndSaysHowMuchWasCut()
    {
        // Arrange: one hostile file must not put a 900,000-character line into the log and the CLI console.
        string value = new('a', LogSafeText.MaxPrintedLength + 7);

        // Act
        string printed = LogSafeText.Printable(value);

        // Assert
        printed.ShouldBe($"{new string('a', LogSafeText.MaxPrintedLength)}… (characters cut: 7)");
    }

    [Fact]
    public void Printable_ACutThroughACharacterOfTwoHalves_KeepsNeitherHalf()
    {
        // Arrange: the cap falls between the two UTF-16 halves of one emoji.
        string value = new string('a', LogSafeText.MaxPrintedLength - 1) + "\U0001F600" + "tail";

        // Act
        string printed = LogSafeText.Printable(value);

        // Assert
        printed.ShouldBe($"{new string('a', LogSafeText.MaxPrintedLength - 1)}… (characters cut: 6)");
    }

    [Fact]
    public void Printable_ACharacterOfTwoHalvesEndingAtTheCap_IsKeptWhole()
    {
        // Arrange: the emoji's second half is the last character the cap keeps.
        string value = new string('a', LogSafeText.MaxPrintedLength - 2) + "\U0001F600" + "tail";

        // Act
        string printed = LogSafeText.Printable(value);

        // Assert
        printed.ShouldBe($"{new string('a', LogSafeText.MaxPrintedLength - 2)}\U0001F600… (characters cut: 4)");
    }
}

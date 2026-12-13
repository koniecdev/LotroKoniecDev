using LotroKoniecDev.Domain.Models;

namespace LotroKoniecDev.Tests.Unit.Tests.Models;

public sealed class TranslationTests
{
    [Fact]
    public void HasArguments_WithArgsOrder_ShouldReturnTrue()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = 100,
            Content = "Test content",
            ArgsOrder = [0, 1, 2],
            ArgsId = [1, 2, 3]
        };

        // Assert
        translation.HasArguments.ShouldBeTrue();
    }

    [Fact]
    public void HasArguments_WithNullArgsOrder_ShouldReturnFalse()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = 100,
            Content = "Test content",
            ArgsOrder = null,
            ArgsId = null
        };

        // Assert
        translation.HasArguments.ShouldBeFalse();
    }

    [Fact]
    public void HasArguments_WithEmptyArgsOrder_ShouldReturnFalse()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = 100,
            Content = "Test content",
            ArgsOrder = [],
            ArgsId = []
        };

        // Assert
        translation.HasArguments.ShouldBeFalse();
    }

    [Fact]
    public void FragmentId_ShouldReturnGossipIdAsUlong()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = 12345,
            Content = "Test"
        };

        // Assert
        translation.FragmentId.ShouldBe(12345UL);
    }

    [Fact]
    public void FragmentId_WithMaxUnsignedGossipId_ShouldReturnSameValueWithoutNarrowing()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = ulong.MaxValue,
            Content = "Test"
        };

        // Assert: an int would truncate anything above int.MaxValue.
        translation.FragmentId.ShouldBe(ulong.MaxValue);
    }

    [Fact]
    public void GetPieces_WithoutSeparator_ShouldReturnSinglePiece()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = 100,
            Content = "Simple text content"
        };

        // Act
        string[] pieces = translation.GetPieces();

        // Assert
        pieces.Length.ShouldBe(1);
        pieces[0].ShouldBe("Simple text content");
    }

    [Fact]
    public void GetPieces_WithSeparator_ShouldSplitContent()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = 100,
            Content = "Part1<--DO_NOT_TOUCH!-->Part2<--DO_NOT_TOUCH!-->Part3"
        };

        // Act
        string[] pieces = translation.GetPieces();

        // Assert
        pieces.Length.ShouldBe(3);
        pieces[0].ShouldBe("Part1");
        pieces[1].ShouldBe("Part2");
        pieces[2].ShouldBe("Part3");
    }

    [Fact]
    public void GetPieces_WithEmptyParts_ShouldPreserveEmptyStrings()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 1,
            GossipId = 100,
            Content = "<--DO_NOT_TOUCH!-->Middle<--DO_NOT_TOUCH!-->"
        };

        // Act
        string[] pieces = translation.GetPieces();

        // Assert
        pieces.Length.ShouldBe(3);
        pieces[0].ShouldBeEmpty();
        pieces[1].ShouldBe("Middle");
        pieces[2].ShouldBeEmpty();
    }

    [Theory]
    [InlineData("\0", '\0')]
    [InlineData("Witaj\u0007", '\u0007')]
    [InlineData("\u000BWitaj", '\u000B')]
    [InlineData("Wi\u001Btaj", '\u001B')]
    [InlineData("Witaj\u007F", '\u007F')]
    [InlineData("Witaj\u0085świecie", '\u0085')]
    [InlineData("Witaj\u009F", '\u009F')]
    [InlineData("Witaj\u2028świecie", '\u2028')]
    [InlineData("Witaj\u2029świecie", '\u2029')]
    [InlineData("Witaj<--DO_NOT_\u0007TOUCH!-->", '\u0007')]
    [InlineData("Witaj <--DO_NOT_TOUCH!-->\u001B, \u0007", '\u001B')]
    public void FindUnsupportedCharacter_TextWithACharacterTheGameDoesNotUse_ShouldReturnTheFirstOne(
        string content, char expected)
    {
        // Arrange
        Translation translation = new() { Content = content };

        // Act
        char? found = translation.FindUnsupportedCharacter();

        // Assert
        found.ShouldBe(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Zażółć gęślą jaźń <--DO_NOT_TOUCH!-->")]
    [InlineData("Witaj\tświecie\r\n")]
    [InlineData(@"Witaj\nświecie")]
    [InlineData(" ~\u00A0")]
    [InlineData("\u2027\u202A")]
    [InlineData("\u200B\u202E\uFEFF")]
    [InlineData("😀")]
    public void FindUnsupportedCharacter_AnyOtherText_ShouldReturnNull(string content)
    {
        // Arrange: the neighbours of each forbidden range, and the invisible characters a save keeps (#1580).
        Translation translation = new() { Content = content };

        // Act
        char? found = translation.FindUnsupportedCharacter();

        // Assert
        found.ShouldBeNull();
    }

    [Fact]
    public void ToString_ShouldReturnFormattedString()
    {
        // Arrange
        Translation translation = new()
        {
            FileId = 12345,
            GossipId = 67890,
            Content = "Test content here"
        };

        // Act
        string result = translation.ToString();

        // Assert
        result.ShouldBe("Translation[File=12345, Gossip=67890, Length=17]");
    }
}

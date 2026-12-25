using LotroKoniecDev.Domain.Models;

namespace LotroKoniecDev.Tests.Unit.Tests.Models;

/// <summary>
/// Which font numbers the patcher changes in a record of the game file, and which it leaves alone (ADR-0083 §2).
/// </summary>
public sealed class GameFontRuleTests
{
    private const int LayoutFileId = 0x22000002;
    private const int DefaultFontFileId = 0x58000000;

    // Every constant below is hex text, in the order the bytes have in the game file.
    private const string ElementFont = "E9060000";
    private const string MarkedTextFont = "7A040000";

    private const string VerdanaBold16 = "FD000042";
    private const string LucidaConsole12 = "28000042";
    private const string FixedSys15 = "27000042";
    private const string Verdana14 = "01000042";
    private const string Verdana16 = "18000042";
    private const string Arial12 = "29000042";

    private const int Verdana14Id = 0x42000001;
    private const int Verdana16Id = 0x42000018;

    [Theory]
    [InlineData(ElementFont, VerdanaBold16, Verdana16, Verdana16Id)]
    [InlineData(ElementFont, LucidaConsole12, Verdana14, Verdana14Id)]
    [InlineData(ElementFont, FixedSys15, Verdana14, Verdana14Id)]
    [InlineData(MarkedTextFont, VerdanaBold16, Verdana16, Verdana16Id)]
    [InlineData(MarkedTextFont, LucidaConsole12, Verdana14, Verdana14Id)]
    [InlineData(MarkedTextFont, FixedSys15, Verdana14, Verdana14Id)]
    public void Replace_LayoutWithAFontWithoutPolishLetters_ShouldPutTheNewFontInItsPlace(
        string property, string oldFont, string newFont, int newFontId)
    {
        // Arrange: only the new font is listed, so a question about any other number leaves the old one in place.
        byte[] data = Convert.FromHexString($"02000022AABB{property}{oldFont}CCDD");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, fontId => fontId == newFontId);

        // Assert
        result.NewData.ShouldBe(Convert.FromHexString($"02000022AABB{property}{newFont}CCDD"));
        result.LeftAloneCount.ShouldBe(0);
    }

    [Fact]
    public void Replace_LayoutWithSeveralBadFonts_ShouldReplaceEachWithItsOwnNewFont()
    {
        // Arrange: the first two stand right next to each other.
        byte[] data = Convert.FromHexString(
            $"{ElementFont}{VerdanaBold16}{MarkedTextFont}{LucidaConsole12}AA{ElementFont}{FixedSys15}BBCC{ElementFont}{VerdanaBold16}");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBe(Convert.FromHexString(
            $"{ElementFont}{Verdana16}{MarkedTextFont}{Verdana14}AA{ElementFont}{Verdana14}BBCC{ElementFont}{Verdana16}"));
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("", "AABBCCDDEE")]
    [InlineData("AA", "")]
    [InlineData("AABB", "CC")]
    [InlineData("AABBCC", "DDEE")]
    [InlineData("AABBCCDD", "EEFF11")]
    [InlineData("AABBCCDDEE", "")]
    public void Replace_LayoutWithABadFontAtAnyPosition_ShouldReplaceIt(string before, string after)
    {
        // Arrange
        byte[] data = Convert.FromHexString($"{before}{ElementFont}{VerdanaBold16}{after}");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBe(Convert.FromHexString($"{before}{ElementFont}{Verdana16}{after}"));
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("", VerdanaBold16)]
    [InlineData("AA", LucidaConsole12)]
    [InlineData("AABBCC", FixedSys15)]
    [InlineData("AABBCCDD", VerdanaBold16)]
    [InlineData("AABBCCDDEE", LucidaConsole12)]
    public void Replace_LayoutWithABadNumberAndNoPropertyBeforeIt_ShouldChangeNothing(string before, string oldFont)
    {
        // Arrange: such a number is there by chance, so it does not count as left alone either.
        byte[] data = Convert.FromHexString($"{before}{oldFont}EEFF");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("E8060000")]
    [InlineData("EA060000")]
    [InlineData("E9070000")]
    [InlineData("E9060100")]
    [InlineData("E9060001")]
    [InlineData("79040000")]
    [InlineData("7B040000")]
    [InlineData("7A060000")]
    [InlineData("7A040100")]
    [InlineData("7A040001")]
    public void Replace_LayoutWithABadNumberAfterAnotherProperty_ShouldChangeNothing(string property)
    {
        // Arrange
        byte[] data = Convert.FromHexString($"AABB{property}{VerdanaBold16}CCDD");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("00")]
    [InlineData("AABB")]
    [InlineData("AABBCC")]
    [InlineData("00000000")]
    [InlineData(Verdana14)]
    public void Replace_LayoutWithBytesBetweenThePropertyAndTheBadNumber_ShouldChangeNothing(string between)
    {
        // Arrange
        byte[] data = Convert.FromHexString($"AABB{ElementFont}{between}{VerdanaBold16}CCDD");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(Verdana14)]
    [InlineData(Verdana16)]
    [InlineData(Arial12)]
    [InlineData("26000042")]
    [InlineData("FC000042")]
    [InlineData("FE000042")]
    [InlineData("FD000041")]
    [InlineData("FD010042")]
    [InlineData("FD000142")]
    public void Replace_LayoutWithAnotherNumberAfterTheProperty_ShouldChangeNothing(string number)
    {
        // Arrange
        byte[] data = Convert.FromHexString($"AABB{ElementFont}{number}{MarkedTextFont}{number}CCDD");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("FD")]
    [InlineData("FD00")]
    [InlineData("FD0000")]
    public void Replace_LayoutThatEndsInsideTheFontNumber_ShouldChangeNothing(string startOfNumber)
    {
        // Arrange
        byte[] data = Convert.FromHexString($"AABB{ElementFont}{startOfNumber}");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(LayoutFileId, "")]
    [InlineData(LayoutFileId, "FD")]
    [InlineData(LayoutFileId, "FD0000")]
    [InlineData(DefaultFontFileId, "")]
    [InlineData(DefaultFontFileId, "28")]
    [InlineData(DefaultFontFileId, "280000")]
    public void Replace_RecordShorterThanOneNumber_ShouldChangeNothing(int fileId, string content)
    {
        // Arrange
        byte[] data = Convert.FromHexString(content);

        // Act
        GameFontChange result = GameFontRule.Replace(fileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(LayoutFileId, "000006E9420000FD")]
    [InlineData(LayoutFileId, "000006E9FD000042")]
    [InlineData(LayoutFileId, "E9060000420000FD")]
    [InlineData(LayoutFileId, "0000047A42000028")]
    [InlineData(DefaultFontFileId, "AABB42000028CCDD")]
    public void Replace_NumbersInTheOtherByteOrder_ShouldChangeNothing(int fileId, string content)
    {
        // Arrange
        byte[] data = Convert.FromHexString(content);

        // Act
        GameFontChange result = GameFontRule.Replace(fileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(LayoutFileId, $"AABB{ElementFont}{VerdanaBold16}CCDD")]
    [InlineData(DefaultFontFileId, $"AABB{LucidaConsole12}CCDD")]
    public void Replace_ANumberIsReplaced_ShouldNotChangeTheArrayItGot(int fileId, string content)
    {
        // Arrange
        byte[] data = Convert.FromHexString(content);

        // Act
        GameFontChange result = GameFontRule.Replace(fileId, data, _ => true);

        // Assert
        result.NewData.ShouldNotBeNull();
        data.ShouldBe(Convert.FromHexString(content));
    }

    [Theory]
    [InlineData(LayoutFileId, $"{ElementFont}{VerdanaBold16}", $"{ElementFont}{Verdana16}")]
    [InlineData(DefaultFontFileId, LucidaConsole12, Verdana14)]
    public void Replace_LongRecordWithOneBadFont_ShouldChangeOnlyThatNumber(int fileId, string oldBytes, string newBytes)
    {
        // Arrange: 251 is a prime, so each of the bytes around the number differs from the ones next to it.
        byte[] before = [.. Enumerable.Range(0, 1001).Select(index => (byte)(index % 251))];
        byte[] after = [.. Enumerable.Range(0, 3000).Select(index => (byte)(index % 251))];
        byte[] data = [.. before, .. Convert.FromHexString(oldBytes), .. after];

        // Act
        GameFontChange result = GameFontRule.Replace(fileId, data, _ => true);

        // Assert
        result.NewData.ShouldBe([.. before, .. Convert.FromHexString(newBytes), .. after]);
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData($"{ElementFont}{VerdanaBold16}{MarkedTextFont}{LucidaConsole12}", $"{ElementFont}{VerdanaBold16}{MarkedTextFont}{Verdana14}")]
    [InlineData($"{ElementFont}{FixedSys15}{MarkedTextFont}{VerdanaBold16}", $"{ElementFont}{Verdana14}{MarkedTextFont}{VerdanaBold16}")]
    public void Replace_LayoutWhereOneNewFontIsNotListed_ShouldReplaceOnlyTheOther(string content, string expected)
    {
        // Arrange
        byte[] data = Convert.FromHexString(content);

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, fontId => fontId != Verdana16Id);

        // Assert
        result.NewData.ShouldBe(Convert.FromHexString(expected));
        result.LeftAloneCount.ShouldBe(1);
    }

    [Fact]
    public void Replace_LayoutWhereNoNewFontIsListed_ShouldCountEveryBadFontAsLeftAlone()
    {
        // Arrange
        byte[] data = Convert.FromHexString(
            $"{ElementFont}{VerdanaBold16}{ElementFont}{VerdanaBold16}{MarkedTextFont}{LucidaConsole12}{ElementFont}{Arial12}{FixedSys15}");

        // Act
        GameFontChange result = GameFontRule.Replace(LayoutFileId, data, _ => false);

        // Assert: the number after the good font has no property before it, so it is not counted.
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(3);
    }

    [Theory]
    [InlineData("AABBCCDDEE", LucidaConsole12, "FF", Verdana14, Verdana14Id)]
    [InlineData("AABBCCDDEE", VerdanaBold16, "FF", Verdana16, Verdana16Id)]
    [InlineData("AABBCCDDEE", FixedSys15, "FF", Verdana14, Verdana14Id)]
    [InlineData("", LucidaConsole12, "", Verdana14, Verdana14Id)]
    [InlineData("", LucidaConsole12, "AABB", Verdana14, Verdana14Id)]
    [InlineData("AABB", LucidaConsole12, "", Verdana14, Verdana14Id)]
    [InlineData(ElementFont, LucidaConsole12, "", Verdana14, Verdana14Id)]
    public void Replace_DefaultFontRecordWithOneBadNumber_ShouldPutTheNewFontInItsPlace(
        string before, string oldFont, string after, string newFont, int newFontId)
    {
        // Arrange: this record has no property id before its number.
        byte[] data = Convert.FromHexString($"{before}{oldFont}{after}");

        // Act
        GameFontChange result = GameFontRule.Replace(DefaultFontFileId, data, fontId => fontId == newFontId);

        // Assert
        result.NewData.ShouldBe(Convert.FromHexString($"{before}{newFont}{after}"));
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("AABBCCDDEEFF")]
    [InlineData($"AABB{Verdana14}CC")]
    [InlineData($"AABB{Arial12}CC")]
    public void Replace_DefaultFontRecordWithNoBadNumber_ShouldChangeNothing(string content)
    {
        // Arrange
        byte[] data = Convert.FromHexString(content);

        // Act
        GameFontChange result = GameFontRule.Replace(DefaultFontFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData($"AA{LucidaConsole12}BB{LucidaConsole12}CC", 2)]
    [InlineData($"{LucidaConsole12}{LucidaConsole12}", 2)]
    [InlineData($"AA{LucidaConsole12}BB{VerdanaBold16}CC", 2)]
    [InlineData($"AA{FixedSys15}BB{LucidaConsole12}CC", 2)]
    [InlineData($"AA{ElementFont}{VerdanaBold16}BB{FixedSys15}CC", 2)]
    [InlineData($"AA{FixedSys15}BB{LucidaConsole12}CC{VerdanaBold16}", 3)]
    public void Replace_DefaultFontRecordWithMoreThanOneBadNumber_ShouldLeaveThemAllAlone(string content, int expectedCount)
    {
        // Arrange
        byte[] data = Convert.FromHexString(content);

        // Act
        GameFontChange result = GameFontRule.Replace(DefaultFontFileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(expectedCount);
    }

    [Theory]
    [InlineData($"AA{VerdanaBold16}BB{LucidaConsole12}CC")]
    [InlineData($"AA{LucidaConsole12}BB{VerdanaBold16}CC")]
    public void Replace_DefaultFontRecordWithTwoBadNumbersAndOneNewFontListed_ShouldLeaveBothAlone(string content)
    {
        // Arrange: a missing new font must not make the other number look like the only one.
        byte[] data = Convert.FromHexString(content);

        // Act
        GameFontChange result = GameFontRule.Replace(DefaultFontFileId, data, fontId => fontId != Verdana16Id);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(2);
    }

    [Theory]
    [InlineData(LucidaConsole12, Verdana14Id)]
    [InlineData(FixedSys15, Verdana14Id)]
    [InlineData(VerdanaBold16, Verdana16Id)]
    public void Replace_DefaultFontRecordWhereTheNewFontIsNotListed_ShouldLeaveTheNumberAlone(string oldFont, int missingFontId)
    {
        // Arrange
        byte[] data = Convert.FromHexString($"AABB{oldFont}CC");

        // Act
        GameFontChange result = GameFontRule.Replace(DefaultFontFileId, data, fontId => fontId != missingFontId);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(1);
    }

    [Theory]
    [InlineData(0x58000001)]
    [InlineData(0x57FFFFFF)]
    [InlineData(0x21FFFFFF)]
    [InlineData(0x23000000)]
    [InlineData(0x25000001)]
    [InlineData(0x42000018)]
    public void Replace_RecordThatCannotNameAFont_ShouldChangeNothing(int fileId)
    {
        // Arrange: one bad number, right after a property, so both kinds of search would find it.
        byte[] data = Convert.FromHexString($"AABB{ElementFont}{VerdanaBold16}CCDD");

        // Act
        GameFontChange result = GameFontRule.Replace(fileId, data, _ => true);

        // Assert
        result.NewData.ShouldBeNull();
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(0x22000000)]
    [InlineData(0x22000045)]
    [InlineData(0x220008EA)]
    [InlineData(0x22FFFFFF)]
    public void Replace_AnyLayout_ShouldReplaceTheBadFont(int fileId)
    {
        // Arrange
        byte[] data = Convert.FromHexString($"{MarkedTextFont}{VerdanaBold16}");

        // Act
        GameFontChange result = GameFontRule.Replace(fileId, data, _ => true);

        // Assert
        result.NewData.ShouldBe(Convert.FromHexString($"{MarkedTextFont}{Verdana16}"));
        result.LeftAloneCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(LayoutFileId, $"AA{ElementFont}{VerdanaBold16}{MarkedTextFont}{LucidaConsole12}BB{ElementFont}{FixedSys15}")]
    [InlineData(DefaultFontFileId, VerdanaBold16)]
    [InlineData(DefaultFontFileId, $"AABB{LucidaConsole12}CC")]
    [InlineData(DefaultFontFileId, $"AABB{FixedSys15}CC")]
    public void Replace_ItsOwnResult_ShouldFindNothing(int fileId, string content)
    {
        // Arrange
        GameFontChange first = GameFontRule.Replace(fileId, Convert.FromHexString(content), _ => true);
        byte[] newData = first.NewData.ShouldNotBeNull();

        // Act
        GameFontChange second = GameFontRule.Replace(fileId, newData, _ => true);

        // Assert
        second.NewData.ShouldBeNull();
        second.LeftAloneCount.ShouldBe(0);
    }

    [Fact]
    public void Replace_NullData_ShouldThrowArgumentNullException()
    {
        // Act
        Action action = () => GameFontRule.Replace(LayoutFileId, null!, _ => true);

        // Assert
        action.ShouldThrow<ArgumentNullException>();
    }

    [Fact]
    public void Replace_NullIsListed_ShouldThrowArgumentNullException()
    {
        // Arrange: an empty record never asks, so only the guard can throw.
        byte[] data = [];

        // Act
        Action action = () => GameFontRule.Replace(LayoutFileId, data, null!);

        // Assert
        action.ShouldThrow<ArgumentNullException>();
    }

    [Theory]
    [InlineData(0x22000000, true)]
    [InlineData(0x22000002, true)]
    [InlineData(0x22000045, true)]
    [InlineData(0x22FFFFFF, true)]
    [InlineData(0x58000000, true)]
    [InlineData(0x58000001, false)]
    [InlineData(0x57FFFFFF, false)]
    [InlineData(0x21FFFFFF, false)]
    [InlineData(0x23000000, false)]
    [InlineData(0x25000001, false)]
    [InlineData(0x42000018, false)]
    [InlineData(0x00000022, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(unchecked((int)0xA2000002), false)]
    public void CanNameFont_FileId_ShouldBeTrueOnlyForALayoutAndTheDefaultFontRecord(int fileId, bool expected)
    {
        // Act
        bool result = GameFontRule.CanNameFont(fileId);

        // Assert
        result.ShouldBe(expected);
    }

    [Fact]
    public void RequiredFileIds_ShouldBeTheThreeRecordsThatNameABadFontToday()
    {
        // Act
        IReadOnlyList<int> result = GameFontRule.RequiredFileIds;

        // Assert
        result.ShouldBe([0x22000002, 0x22000045, 0x58000000]);
    }
}

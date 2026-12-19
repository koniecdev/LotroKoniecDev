using LotroKoniecDev.Infrastructure.GameSearch;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>The Valve text of Steam's library list and app manifests, which other accounts on the PC may write (#1682).</summary>
public sealed class SteamKeyValuesParserTests
{
    [Fact]
    public void Parse_TheLibraryListSteamWritesToday_ReturnsEveryValueWithItsKeys()
    {
        // Arrange
        const string text = """
            "libraryfolders"
            {
                "0"
                {
                    "path"        "C:\\Program Files (x86)\\Steam"
                    "apps"
                    {
                        "228980"        "406950323"
                    }
                }
                "1"
                {
                    "path"        "D:\\SteamLibrary"
                }
            }
            """;

        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(text);

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.Read);
        parsed.Pairs.Select(pair => (string.Join('/', pair.Keys), pair.Value)).ShouldBe(
        [
            ("libraryfolders/0/path", @"C:\Program Files (x86)\Steam"),
            ("libraryfolders/0/apps/228980", "406950323"),
            ("libraryfolders/1/path", @"D:\SteamLibrary")
        ]);
    }

    [Fact]
    public void Parse_TheLibraryListOfOlderSteam_ReturnsTheNumberedPathsAndTheOtherKeys()
    {
        // Arrange
        const string text = """
            "LibraryFolders"
            {
                "TimeNextStatsReport"        "1561832478"
                "ContentStatsID"        "-158337411110112736"
                "1"        "E:\\Games\\Steam"
            }
            """;

        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(text);

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.Read);
        parsed.Pairs.Select(pair => (string.Join('/', pair.Keys), pair.Value)).ShouldBe(
        [
            ("LibraryFolders/TimeNextStatsReport", "1561832478"),
            ("LibraryFolders/ContentStatsID", "-158337411110112736"),
            ("LibraryFolders/1", @"E:\Games\Steam")
        ]);
    }

    [Theory]
    [InlineData("\"k\" \"D:\\\\Steam Library\"", @"D:\Steam Library")]
    [InlineData("\"k\" \"say \\\"hi\\\"\"", "say \"hi\"")]
    [InlineData("\"k\" \"D:\\Games\"", @"D:\Games")]
    [InlineData("\"k\" \"a\\tb\"", "a\tb")]
    [InlineData("\"k\" \"a\\nb\"", "a\nb")]
    [InlineData("\"k\" \"\"", "")]
    [InlineData("\"k\" \"Łódź\"", "Łódź")]
    public void Parse_AValueWithEscapes_ReadsTheTextSteamMeant(string text, string expected)
    {
        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(text);

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.Read);
        parsed.Pairs.ShouldHaveSingleItem().Value.ShouldBe(expected);
    }

    [Fact]
    public void Parse_TabsCommentsAndAByteOrderMark_AreSkipped()
    {
        // Arrange
        const string text = "\uFEFF// written by Steam\r\n\"AppState\"\r\n{\r\n\t\"installdir\"\t\t\"Lord of the Rings Online\" // the folder\r\n}\r\n";

        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(text);

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.Read);
        SteamKeyValue pair = parsed.Pairs.ShouldHaveSingleItem();
        pair.Keys.ShouldBe(["AppState", "installdir"]);
        pair.Value.ShouldBe("Lord of the Rings Online");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\t ")]
    [InlineData("// only a comment")]
    public void Parse_NoKeys_ReadsNoValues(string text)
    {
        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(text);

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.Read);
        parsed.Pairs.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("\"a\" \"b")]
    [InlineData("\"a\" {")]
    [InlineData("\"a\" { \"b\" \"c\" } }")]
    [InlineData("}")]
    [InlineData("\"a\" { \"b\" }")]
    [InlineData("{ }")]
    [InlineData("\"a\"")]
    [InlineData("a \"b\"")]
    [InlineData("\"a\" b")]
    [InlineData("\"a\" / \"b\"")]
    [InlineData("\"a\" \"b\" /")]
    [InlineData("\"a\" \"b\\")]
    [InlineData("\"a\" { \"b\" } \"c\"")]
    public void Parse_BrokenText_IsBroken(string text)
    {
        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(text);

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.Broken);
        parsed.Pairs.ShouldBeEmpty();
    }

    [Fact]
    public void Parse_NestingAtTheLimit_Reads()
    {
        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(Nested(SteamKeyValuesParser.MaxDepth));

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.Read);
        parsed.Pairs.ShouldHaveSingleItem().Keys.Count.ShouldBe(SteamKeyValuesParser.MaxDepth + 1);
    }

    [Theory]
    [InlineData(SteamKeyValuesParser.MaxDepth + 1)]
    [InlineData(10_000)]
    public void Parse_NestingOverTheLimit_IsTooDeep(int depth)
    {
        // Act
        SteamKeyValues parsed = SteamKeyValuesParser.Parse(Nested(depth));

        // Assert
        parsed.Status.ShouldBe(SteamFileStatus.TooDeep);
        parsed.Pairs.ShouldBeEmpty();
    }

    private static string Nested(int depth) =>
        string.Concat(Enumerable.Repeat("\"k\" { ", depth)) + "\"leaf\" \"value\"" + string.Concat(Enumerable.Repeat(" }", depth));
}

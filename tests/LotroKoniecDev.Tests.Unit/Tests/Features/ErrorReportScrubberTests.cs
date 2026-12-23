using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Parsers;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>The forms a player's name takes in the app's log lines and exceptions (spec 0020, "Scrubbing").</summary>
public sealed class ErrorReportScrubberTests
{
    private static readonly ComputerNames Janek = new("Janek", @"C:\Users\Janek", "JANEK-PC", "janek-pc");

    [Theory]
    [InlineData(@"Access to the path 'C:\Users\Janek\Games\client.dat' is denied.", @"Access to the path '%USERPROFILE%\Games\client.dat' is denied.")]
    [InlineData(@"Access to the path 'C:\Users\Janek' is denied.", "Access to the path '%USERPROFILE%' is denied.")]
    [InlineData(@"The folder is C:\Users\Janek", "The folder is %USERPROFILE%")]
    [InlineData("The folder is C:\\Users\\Janek\r\nNext line", "The folder is %USERPROFILE%\r\nNext line")]
    [InlineData(@"c:\users\JANEK\Games", @"%USERPROFILE%\Games")]
    [InlineData("C:/Users/Janek/Games", "%USERPROFILE%/Games")]
    [InlineData(@"{""path"":""C:\\Users\\Janek\\Games""}", @"{""path"":""%USERPROFILE%\\Games""}")]
    [InlineData("file:///C:/Users/Janek/Games", "file:///%USERPROFILE%/Games")]
    public void Scrub_ThePlayersOwnFolder_BecomesThePlaceholderAndKeepsTheRest(string text, string expected)
    {
        // Arrange
        ErrorReportScrubber sut = new(Janek);

        // Act
        string scrubbed = sut.Scrub(text);

        // Assert
        scrubbed.ShouldBe(expected);
    }

    [Theory]
    [InlineData(@"'C:\Users\Jan Kowalski\Games' is missing.", @"'C:\Users\<user>\Games' is missing.")]
    [InlineData(@"D:\Users\Ola\Games", @"D:\Users\<user>\Games")]
    [InlineData(@"\\nas\Users\Ola\Games", @"\\nas\Users\<user>\Games")]
    [InlineData(@"\\?\C:\Users\Ola\Games", @"\\?\C:\Users\<user>\Games")]
    [InlineData(@"C:\Users\JANKOW~1\AppData", @"C:\Users\<user>\AppData")]
    [InlineData(@"'C:\Users\O'Brien\Games' is missing.", @"'C:\Users\<user>\Games' is missing.")]
    [InlineData(@"'C:\Users\Ola (2)' is missing.", @"'C:\Users\<user>' is missing.")]
    [InlineData(@"C:\Users\Łukasz\Games", @"C:\Users\<user>\Games")]
    [InlineData(@"C:\\Users\\Ola\\Games", @"C:\\Users\\<user>\\Games")]
    [InlineData(@"c:\users\ola\games", @"c:\users\<user>\games")]
    public void Scrub_TheFolderOfAnotherAccount_LosesOnlyTheName(string text, string expected)
    {
        // Arrange: a path can name another account, such as a game folder in that account's profile.
        ErrorReportScrubber sut = new(Janek);

        // Act
        string scrubbed = sut.Scrub(text);

        // Assert
        scrubbed.ShouldBe(expected);
    }

    [Fact]
    public void Scrub_AnotherAccountWhoseNameStartsLikeThePlayers_LeavesNoPartOfTheName()
    {
        // Arrange
        ErrorReportScrubber sut = new(new ComputerNames("Jan", @"C:\Users\Jan", "PC", "PC"));

        // Act
        string scrubbed = sut.Scrub(@"C:\Users\Janek\Games and C:\Users\Jan Kowalski\Games");

        // Assert
        scrubbed.ShouldBe(@"C:\Users\<user>\Games and C:\Users\<user>\Games");
    }

    [Theory]
    [InlineData("The owner is Janek.", "The owner is <user>.")]
    [InlineData(@"JANEK-PC\Janek", @"<machine>\<user>")]
    [InlineData("host janek-pc, user JANEK", "host <machine>, user <user>")]
    [InlineData("Janek_backup", "<user>_backup")]
    public void Scrub_ABareName_IsReplacedAsAWholeWordIgnoringCase(string text, string expected)
    {
        // Arrange
        ErrorReportScrubber sut = new(Janek);

        // Act
        string scrubbed = sut.Scrub(text);

        // Assert
        scrubbed.ShouldBe(expected);
    }

    [Theory]
    [InlineData("January, a PCI card")]
    [InlineData("Marjan, an APC unit")]
    [InlineData("Jan2 and 2Jan")]
    public void Scrub_ANameInsideALongerWord_StaysBecauseTheWordIsNotTheName(string text)
    {
        // Arrange
        ErrorReportScrubber sut = new(new ComputerNames("Jan", @"C:\Users\Jan", "PC", "PC"));

        // Act
        string scrubbed = sut.Scrub(text);

        // Assert
        scrubbed.ShouldBe(text);
    }

    [Fact]
    public void Scrub_AUserFolderNamedUnlikeTheAccount_RemovesBothNames()
    {
        // Arrange: Windows keeps the folder's name when the player renames the account.
        ErrorReportScrubber sut = new(new ComputerNames("Artur", @"C:\Users\konie", "PC-1", "PC-1"));

        // Act
        string scrubbed = sut.Scrub(@"Artur plays from D:\Gry\konie\LOTRO");

        // Assert
        scrubbed.ShouldBe(@"<user> plays from D:\Gry\<user>\LOTRO");
    }

    [Fact]
    public void Scrub_AnAccountNamedUser_NeverScrubsItsOwnPlaceholder()
    {
        // Arrange
        ErrorReportScrubber sut = new(new ComputerNames("user", @"C:\Users\user", "PC-1", "PC-1"));

        // Act
        string scrubbed = sut.Scrub(@"user opened D:\Users\Ola\Games");

        // Assert
        scrubbed.ShouldBe(@"<user> opened D:\Users\<user>\Games");
    }

    [Theory]
    [InlineData("KOMPUTER-JANKA-W-SALONIE is offline", "<machine> is offline")]
    [InlineData(@"KOMPUTER-JANKA-\Janek has no right", @"<machine>\<user> has no right")]
    [InlineData(@"\\KOMPUTER-JANKA-\Gry\LOTRO", @"\\<machine>\Gry\LOTRO")]
    public void Scrub_AComputerNameWindowsCutTo15Characters_RemovesBothForms(string text, string expected)
    {
        // Arrange
        ErrorReportScrubber sut = new(new ComputerNames("Janek", @"C:\Users\Janek", "KOMPUTER-JANKA-", "komputer-janka-w-salonie"));

        // Act
        string scrubbed = sut.Scrub(text);

        // Assert
        scrubbed.ShouldBe(expected);
    }

    [Fact]
    public void Scrub_AnAccountNameWithBrackets_IsReplacedAsText()
    {
        // Arrange: the name must not be read as a part of the expression.
        ErrorReportScrubber sut = new(new ComputerNames("Janek (2)", @"C:\Users\Janek (2)", "PC-1", "PC-1"));

        // Act
        string scrubbed = sut.Scrub("Janek (2) is the owner");

        // Assert
        scrubbed.ShouldBe("<user> is the owner");
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\StandingStoneGames\The Lord of the Rings Online")]
    [InlineData("2026-12-13 10:00:00.000 [INF] Translation file sync: UpToDate ")]
    [InlineData("")]
    public void Scrub_ATextWithNoName_StaysWhole(string text)
    {
        // Arrange
        ErrorReportScrubber sut = new(Janek);

        // Act
        string scrubbed = sut.Scrub(text);

        // Assert
        scrubbed.ShouldBe(text);
    }

    [Fact]
    public void Scrub_NoNameIsKnown_StillRemovesTheNameInAUserFolder()
    {
        // Arrange: Windows can refuse every one of these names.
        ErrorReportScrubber sut = new(new ComputerNames(string.Empty, string.Empty, string.Empty, " "));

        // Act
        string scrubbed = sut.Scrub(@"A line from C:\Users\Janek\Games with spaces");

        // Assert
        scrubbed.ShouldBe(@"A line from C:\Users\<user>\Games with spaces");
    }

    [Fact]
    public void Scrub_TheWarningAboutARejectedLineWithTabs_RemovesTheNamesBetweenThem()
    {
        // Arrange: with a wrong file chosen in the settings, a rejected line can be any text. The code that
        // shows a tab must not touch the name, or the name would no longer be a word of its own.
        ErrorReportScrubber sut = new(Janek);
        string warning = new TranslationFileParser().ParseLine("1\tJanek\tJANEK-PC\t2").Error.Message;

        // Act
        string scrubbed = sut.Scrub(warning);

        // Assert
        scrubbed.ShouldEndWith("in line '1[U+0009]<user>[U+0009]<machine>[U+0009]2'");
    }
}

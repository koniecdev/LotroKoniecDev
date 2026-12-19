using LotroKoniecDev.Infrastructure.GameSearch;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>Steam's library list and the game's app manifest, read from real files (#1682).</summary>
public sealed class SteamLibraryReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-steam-reader-tests-{Guid.NewGuid():N}");
    private readonly SteamLibraryReader _sut = new();

    private string LibraryListFile => Path.Combine(_root, "steamapps", "libraryfolders.vdf");

    private string ManifestFile => Path.Combine(_root, "steamapps", "appmanifest_212500.acf");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void ReadLibraries_SeveralLibraries_ReturnsEachPathInOrder()
    {
        // Arrange
        Write(LibraryListFile, """
            "libraryfolders"
            {
                "0" { "path" "C:\\Program Files (x86)\\Steam" "label" "" }
                "1" { "path" "D:\\SteamLibrary" "apps" { "212500" "17000000000" } }
                "2" { "path" "E:\\Gry\\Steam" }
            }
            """);

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Read);
        list.Libraries.ShouldBe([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary", @"E:\Gry\Steam"]);
        list.File.ShouldBe(LibraryListFile);
    }

    [Fact]
    public void ReadLibraries_OneLibrary_ReturnsIt()
    {
        // Arrange
        Write(LibraryListFile, "\"libraryfolders\" { \"0\" { \"path\" \"C:\\\\Program Files (x86)\\\\Steam\" } }");

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Libraries.ShouldBe([@"C:\Program Files (x86)\Steam"]);
    }

    [Fact]
    public void ReadLibraries_TheFormatOfOlderSteam_ReturnsOnlyTheNumberedPaths()
    {
        // Arrange
        Write(LibraryListFile, """
            "LibraryFolders"
            {
                "TimeNextStatsReport" "1561832478"
                "ContentStatsID" "-158337411110112736"
                "1" "D:\\SteamLibrary"
                "2" "E:\\Steam"
            }
            """);

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Read);
        list.Libraries.ShouldBe([@"D:\SteamLibrary", @"E:\Steam"]);
    }

    [Theory]
    [InlineData("\"libraryfolders\" { \"1\" { \"label\" \"no path here\" } }")]
    [InlineData("\"libraryfolders\" { \"1\" { \"path\" \"\" } }")]
    [InlineData("\"libraryfolders\" { \"x1\" { \"path\" \"D:\\\\SteamLibrary\" } }")]
    [InlineData("\"libraryfolders\" { \"1\" { \"apps\" { \"path\" \"D:\\\\SteamLibrary\" } } }")]
    [InlineData("\"config\" { \"1\" { \"path\" \"D:\\\\SteamLibrary\" } }")]
    [InlineData("")]
    public void ReadLibraries_NoEntryThatNamesALibrary_ReturnsNone(string text)
    {
        // Arrange
        Write(LibraryListFile, text);

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Read);
        list.Libraries.ShouldBeEmpty();
    }

    [Fact]
    public void ReadLibraries_NoFile_IsMissing()
    {
        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Missing);
        list.Libraries.ShouldBeEmpty();
        list.Problem.ShouldBeNull();
    }

    [Fact]
    public void ReadLibraries_BrokenText_IsBrokenWithNoLibraries()
    {
        // Arrange: a crash cut the file in the middle of an entry.
        Write(LibraryListFile, "\"libraryfolders\" { \"0\" { \"path\" \"C:\\\\Steam\" } \"1\" { \"pa");

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Broken);
        list.Libraries.ShouldBeEmpty();
    }

    [Fact]
    public void ReadLibraries_NestedTooDeep_IsTooDeep()
    {
        // Arrange
        Write(LibraryListFile, string.Concat(Enumerable.Repeat("\"k\" { ", 50)) + string.Concat(Enumerable.Repeat("} ", 50)));

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.TooDeep);
    }

    [Theory]
    [InlineData(SteamLibraryReader.MaxFileBytes, SteamFileStatus.Read)]
    [InlineData(SteamLibraryReader.MaxFileBytes + 1, SteamFileStatus.TooLarge)]
    public void ReadLibraries_AtAndOverTheSizeCap_ReadsOnlyUpToTheCap(int size, SteamFileStatus expected)
    {
        // Arrange: blanks are valid text, so only the size decides.
        Directory.CreateDirectory(Path.GetDirectoryName(LibraryListFile)!);
        File.WriteAllBytes(LibraryListFile, Enumerable.Repeat((byte)' ', size).ToArray());

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(expected);
        list.Libraries.ShouldBeEmpty();
    }

    [Fact]
    public void ReadLibraries_AFolderInTheListsPlace_IsUnreadableWithTheProblem()
    {
        // Arrange: a folder cannot be opened as a file.
        Directory.CreateDirectory(LibraryListFile);

        // Act
        SteamLibraryList list = _sut.ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Unreadable);
        list.Libraries.ShouldBeEmpty();
        list.Problem.ShouldNotBeNull();
    }

    [Fact]
    public void ReadInstallFolder_AManifest_ReturnsTheFolderItNames()
    {
        // Arrange
        Write(ManifestFile, """
            "AppState"
            {
                "appid" "212500"
                "name" "The Lord of the Rings Online™"
                "installdir" "Lord of the Rings Online"
                "InstalledDepots" { "212501" { "manifest" "123" "size" "456" } }
            }
            """);

        // Act
        SteamInstallFolder folder = _sut.ReadInstallFolder(_root);

        // Assert
        folder.Status.ShouldBe(SteamFileStatus.Read);
        folder.Name.ShouldBe("Lord of the Rings Online");
        folder.File.ShouldBe(ManifestFile);
    }

    [Fact]
    public void ReadInstallFolder_NoManifest_IsMissing()
    {
        // Act
        SteamInstallFolder folder = _sut.ReadInstallFolder(_root);

        // Assert
        folder.Status.ShouldBe(SteamFileStatus.Missing);
        folder.Name.ShouldBeNull();
    }

    [Theory]
    [InlineData("\"AppState\" { \"appid\" \"212500\" }")]
    [InlineData("\"AppState\" { \"InstalledDepots\" { \"installdir\" \"Lord of the Rings Online\" } }")]
    [InlineData("\"AppState\" { \"installdir\" ")]
    [InlineData("\"Other\" { \"installdir\" \"Lord of the Rings Online\" }")]
    public void ReadInstallFolder_NoFolderNameAtTheTop_IsBroken(string text)
    {
        // Arrange
        Write(ManifestFile, text);

        // Act
        SteamInstallFolder folder = _sut.ReadInstallFolder(_root);

        // Assert
        folder.Status.ShouldBe(SteamFileStatus.Broken);
        folder.Name.ShouldBeNull();
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData(@"..\\..\\Windows")]
    [InlineData(@"Games\\LOTRO")]
    [InlineData("Games/LOTRO")]
    [InlineData(@"C:\\LOTRO")]
    [InlineData("C:")]
    [InlineData(@"\\\\server\\share")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("LOTRO.")]
    [InlineData("LOTRO ")]
    [InlineData(@"LO\tTRO")]
    [InlineData("LO\u0085TRO")]
    [InlineData("LO\u2028TRO")]
    [InlineData("LO\u2029TRO")]
    public void ReadInstallFolder_ANameThatIsNotOnePlainFolder_IsRefused(string installdir)
    {
        // Arrange: the manifest sits in the Steam folder, which every account on the PC may write.
        Write(ManifestFile, $"\"AppState\" {{ \"installdir\" \"{installdir}\" }}");

        // Act
        SteamInstallFolder folder = _sut.ReadInstallFolder(_root);

        // Assert
        folder.Status.ShouldBe(SteamFileStatus.NotAFolderName);
        folder.Name.ShouldBeNull();
    }

    [Theory]
    [InlineData("LOTRO")]
    [InlineData("Lord of the Rings Online")]
    [InlineData("Władca Pierścieni..1")]
    [InlineData(".hidden")]
    public void ReadInstallFolder_OnePlainFolderName_IsAccepted(string installdir)
    {
        // Arrange
        Write(ManifestFile, $"\"AppState\" {{ \"installdir\" \"{installdir}\" }}");

        // Act
        SteamInstallFolder folder = _sut.ReadInstallFolder(_root);

        // Assert
        folder.Status.ShouldBe(SteamFileStatus.Read);
        folder.Name.ShouldBe(installdir);
    }

    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}

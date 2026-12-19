using System.Diagnostics;
using System.Security;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Infrastructure.GameSearch;
using LotroKoniecDev.Infrastructure.Windows.DatFile;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Infrastructure.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using WindowsEventIds = LotroKoniecDev.Infrastructure.Windows.EventIds;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The game search over temporary folders, a registry stand-in and stand-in drives (#1682), so no test reads
/// or writes the real registry or finds the real installs of the PC it runs on (ADR-0069).
/// </summary>
public sealed class DatFileLocatorTests : IDisposable
{
    private const string GameFile = "client_local_English.dat";

    private const string SteamGameFolder = "Lord of the Rings Online";

    /// <summary>Looking for a host that does not exist takes Windows seconds; a refusal from the text takes none.</summary>
    private const int QuickMilliseconds = 1500;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-locator-tests-{Guid.NewGuid():N}");
    private readonly Dictionary<(RegistryHive Hive, string Key, string Value), string> _registry = [];
    private readonly List<SearchDrive> _drives = [];
    private readonly List<string> _scannedRoots = [];
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private Func<string, GameFileWalkResult> _scan = root => new GameFileWalk().Walk(root, GameFile);
    private Func<IReadOnlyList<SearchDrive>> _listDrives;

    private string TempDrive => Path.GetPathRoot(_root)!;

    private string ScanRoot => Path.Combine(_root, "drive");

    private string DefaultSteamFolder => Path.Combine(_root, "steam-default");

    private IReadOnlyList<CapturingLoggerFactory.LogEntry> Log => _loggerFactory.Entries;

    public void Dispose()
    {
        _loggerFactory.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void LocateAll_GameInASecondSteamLibrary_FindsItAsSteamWithoutTheScan()
    {
        // Arrange: Steam keeps the game on another library than its own folder, and says so in its list.
        string steamFolder = Path.Combine(_root, "Steam");
        string library = Path.Combine(_root, "Games", "SteamLibrary");
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = steamFolder.Replace('\\', '/');
        WriteLibraryList(steamFolder, steamFolder, library);
        string gameFile = CreateGame(Path.Combine(library, "steamapps", "common", SteamGameFolder));
        string scanHit = CreateGame(Path.Combine(ScanRoot, "LOTRO"));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.Steam);
        location.DisplayName.ShouldBe($"Steam library ({library})");
        location.NeedsConfirmation.ShouldBeFalse();
        _scannedRoots.ShouldBeEmpty();
        result.Value.ShouldNotContain(found => found.Path == scanHit);
    }

    [Fact]
    public void LocateAll_TheSteamFolderInHklm_IsReadToo()
    {
        // Arrange
        string steamFolder = Path.Combine(_root, "Steam");
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")] = steamFolder;
        string gameFile = CreateGame(Path.Combine(steamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.DisplayName.ShouldBe("Steam");
    }

    [Fact]
    public void LocateAll_TheGameUnderTheOldFolderNameInTheDefaultSteamFolder_IsFound()
    {
        // Arrange
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", "The Lord of the Rings Online"));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.Steam);
        location.DisplayName.ShouldBe("Steam");
    }

    [Fact]
    public void LocateAll_AManifestNamesTheGameFolder_LooksThere()
    {
        // Arrange
        string library = Path.Combine(_root, "SteamLibrary");
        WriteLibraryList(DefaultSteamFolder, library);
        WriteManifest(library, "LOTRO by Steam");
        string gameFile = CreateGame(Path.Combine(library, "steamapps", "common", "LOTRO by Steam"));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamManifestRead && entry.Message.Contains("LOTRO by Steam"));
    }

    [Fact]
    public void LocateAll_ManifestFolderNameThatLeavesTheLibrary_IsRefusedWithAWarning()
    {
        // Arrange: the manifest sits in the Steam folder, which every account on the PC may write.
        string library = Path.Combine(_root, "SteamLibrary");
        WriteLibraryList(DefaultSteamFolder, library);
        WriteManifest(library, @"..\\..\\..\\elsewhere");
        CreateGame(Path.Combine(_root, "elsewhere"));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.IsFailure.ShouldBeTrue();
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFileRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldContain("appmanifest_212500.acf");
    }

    [Fact]
    public void LocateAll_LibrariesOnANetworkPathOrANetworkDrive_AreRefusedWithAWarning()
    {
        // Arrange: opening a path on another host would send the player's Windows credentials there.
        _drives.Add(new SearchDrive(@"N:\", DriveType.Network, () => throw new InvalidOperationException("never asked"), @"N:\"));
        WriteLibraryList(DefaultSteamFolder, @"\\server\share\Steam", @"N:\SteamLibrary", @"\\?\C:\SteamLibrary", "SteamLibrary");
        _scan = _ => EmptyWalk();

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.IsFailure.ShouldBeTrue();
        List<CapturingLoggerFactory.LogEntry> refusals = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ToList();
        refusals.Select(entry => entry.Level).ShouldBe([LogLevel.Warning, LogLevel.Warning, LogLevel.Warning, LogLevel.Warning]);
        Log.ShouldNotContain(entry => entry.Message.Contains(@"\\server\share\Steam\steamapps"));
    }

    [Fact]
    public void LocateAll_ASteamFolderThatIsNotAFullLocalPath_IsRefusedWithAWarning()
    {
        // Arrange
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = "Steam";

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFolderRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldContain("HKCU SteamPath");
    }

    [Fact]
    public void LocateAll_TheSameSteamFolderFromTwoPlaces_IsReadOnce()
    {
        // Arrange: Steam writes its own registry value with forward slashes and its own case.
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = DefaultSteamFolder.ToUpperInvariant().Replace('\\', '/');
        WriteLibraryList(DefaultSteamFolder, DefaultSteamFolder);
        CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Source.ShouldBe(DatFileSource.Steam);
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.SteamFolderFound).ShouldBe(1);
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryListRead).ShouldBe(1);
    }

    [Fact]
    public void LocateAll_AnOversizedLibraryList_IsRefusedWithAWarningAndTheSearchGoesOn()
    {
        // Arrange
        Directory.CreateDirectory(Path.Combine(DefaultSteamFolder, "steamapps"));
        File.WriteAllBytes(Path.Combine(DefaultSteamFolder, "steamapps", "libraryfolders.vdf"), new byte[SteamLibraryReader.MaxFileBytes + 1]);
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFileRefused).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public void LocateAll_ABrokenLibraryList_IsLoggedAndTheSearchGoesOn()
    {
        // Arrange
        WriteText(Path.Combine(DefaultSteamFolder, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" { \"0\" {");
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFileBroken).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public void LocateAll_TheRegistryNamesAnInstallFolder_FindsItThere()
    {
        // Arrange
        string installFolder = Path.Combine(_root, "Custom LOTRO");
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\StandingStoneGames\The Lord of the Rings Online", "InstallLocation")] = installFolder;
        string gameFile = CreateGame(installFolder);

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.Registry);
        Log.ShouldNotContain(entry => entry.EventId.Id == WindowsEventIds.NoRegistryInstall);
    }

    [Fact]
    public void LocateAll_ARegistryReadThatFails_IsLoggedAndTheSearchGoesOn()
    {
        // Arrange
        Func<RegistryHive, string, string, string?> failingRegistry = (_, _, _) => throw new SecurityException("Requested registry access is not allowed.");
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator(failingRegistry).LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.RegistryUnreadable)
            .ShouldAllBe(entry => entry.Level == LogLevel.Warning && entry.Exception != null && entry.Exception.GetType() == typeof(SecurityException));
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.RegistryUnreadable).ShouldBe(11);
    }

    [Fact]
    public void LocateAll_NothingInTheKnownPlaces_ScansAndFindsAGameFolderUnderADriveRoot()
    {
        // Arrange: the case of 2026-12-13, a game in <drive>:\LOTRO that is not a Steam install.
        string gameFile = CreateGame(Path.Combine(ScanRoot, "LOTRO"));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.DiskScan);
        location.NeedsConfirmation.ShouldBeTrue();
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.DriveScanned).ShouldHaveSingleItem().Message.ShouldContain("game files 1,");
    }

    [Fact]
    public void LocateAll_DrivesThatAreNotFixedOrNotReady_AreLeftOutAndLogged()
    {
        // Arrange: asking a network or CD drive whether it is ready can wait on it.
        _drives.Add(new SearchDrive(@"N:\", DriveType.Network, () => throw new InvalidOperationException("never asked"), @"N:\"));
        _drives.Add(new SearchDrive(@"E:\", DriveType.CDRom, () => throw new InvalidOperationException("never asked"), @"E:\"));
        _drives.Add(new SearchDrive(@"F:\", DriveType.Fixed, () => false, @"F:\"));

        // Act
        Locator().LocateAll();

        // Assert
        _scannedRoots.ShouldBe([ScanRoot]);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.DriveNotFixed).Select(entry => entry.Message)
            .ShouldBe(["Game search leaves out drive N:\\: it is a Network drive, not a fixed one", "Game search leaves out drive E:\\: it is a CDRom drive, not a fixed one"]);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.DriveNotReady).ShouldHaveSingleItem().Message.ShouldContain(@"F:\");
    }

    [Fact]
    public void LocateAll_AFolderTheScanGaveUpOn_IsLoggedWithTheWindowsErrorCode()
    {
        // Arrange: Windows' link guard answers 448, which .NET hands over as a plain IOException (#1719).
        string folder = Path.Combine(ScanRoot, "Moved Library");
        _scan = _ => EmptyWalk(new GivenUpFolder(folder, new FileSystemProblem(nameof(IOException), unchecked((int)0x800701C0), "The path cannot be traversed because it contains an untrusted mount point.")));

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry givenUp = Log.Where(entry => entry.EventId.Id == WindowsEventIds.FolderGivenUp).ShouldHaveSingleItem();
        givenUp.Message.ShouldBe($"Game search gave up on folder {folder}: IOException 0x800701C0 The path cannot be traversed because it contains an untrusted mount point.");
        givenUp.Level.ShouldBe(LogLevel.Information);
    }

    [Fact]
    public void LocateAll_ManyFoldersGivenUpOnTwoDrives_LogsTwentyAndThenTheCount()
    {
        // Arrange: a drive full of broken folders must not push the rest of the search out of the report's 200 lines.
        string secondRoot = Path.Combine(_root, "drive-2");
        _drives.Add(new SearchDrive(@"G:\", DriveType.Fixed, () => true, secondRoot));
        _scan = root => EmptyWalk(Enumerable.Range(1, 15)
            .Select(number => new GivenUpFolder(Path.Combine(root, $"broken-{number}"), new FileSystemProblem(nameof(IOException), 5, "Access is denied.")))
            .ToArray());

        // Act
        Locator().LocateAll();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.FolderGivenUp).ShouldBe(20);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.MoreFoldersGivenUp).ShouldHaveSingleItem().Message.ShouldEndWith("not listed one by one: 10");
    }

    [Fact]
    public void LocateAll_DrivesThatCannotBeListed_AreLoggedAndTheKnownPlacesAreStillChecked()
    {
        // Arrange
        string installFolder = Path.Combine(_root, "Custom LOTRO");
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\StandingStoneGames\The Lord of the Rings Online", "GameFolder")] = installFolder;
        string gameFile = CreateGame(installFolder);
        _listDrives = () => throw new IOException("The device is not ready.");

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.Where(entry => entry.Level >= LogLevel.Warning).ShouldHaveSingleItem().EventId.Id.ShouldBe(WindowsEventIds.DrivesUnlisted);
        _scannedRoots.ShouldBeEmpty();
    }

    [Fact]
    public void LocateAll_DrivesThatCannotBeListedAndNoGameInTheKnownPlaces_FailsWithNoneFoundAndReportsNoScan()
    {
        // Arrange: with no drive list nothing can be scanned, so the search must not say it scans.
        _listDrives = () => throw new IOException("The device is not ready.");
        List<string> progress = [];

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll(progress.Add);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFileLocation.NoneFound);
        progress.ShouldBeEmpty();
    }

    [Fact]
    public void LocateAll_EachKnownPlace_IsLoggedWithWhetherTheGameIsThere()
    {
        // Arrange
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Locator().LocateAll();

        // Assert
        List<string> checkedPlaces = Log.Where(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked).Select(entry => entry.Message).ToList();
        checkedPlaces.ShouldContain($"Game search checked {Path.Combine(_root, "ssg", GameFile)} (StandingStoneGames); the game file is there: False");
        checkedPlaces.ShouldContain($"Game search checked {gameFile} (Steam); the game file is there: True");
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamFolderAbsent && entry.Message.Contains("HKCU SteamPath"));
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamFileMissing && entry.Message.Contains("libraryfolders.vdf"));
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.NoRegistryInstall);
        Log.Last().Message.ShouldBe("Game search finished; installs found: 1");
    }

    [Fact]
    public void LocateAll_NothingAnywhere_FailsWithNoneFound()
    {
        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFileLocation.NoneFound);
        Log.Last().Message.ShouldBe("Game search finished; installs found: 0");
    }

    [Fact]
    public void LocateAll_AValueWithALineBreak_NeverWritesItIntoTheLog()
    {
        // Arrange: a line break in a value from Steam's file would forge a second log line.
        WriteLibraryList(DefaultSteamFolder, "SteamLibrary\n12:00:00 [WRN] forged");

        // Act
        Locator().LocateAll();

        // Assert
        Log.ShouldNotContain(entry => entry.Message.Contains('\n'));
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ShouldHaveSingleItem().Message.ShouldContain("SteamLibrary?12:00:00");
    }

    [Fact]
    public void LocateAll_ASteamFolderWithANullCharacter_IsRefusedWithAWarningAndTheSearchGoesOn()
    {
        // Arrange: .NET refuses to normalise a path with a null character, and any program of the player can write this value.
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = Path.Combine(_root, "Steam") + "\0x";
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFolderRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldContain("Steam?x");
    }

    [Fact]
    public void LocateAll_TwoRegistryKeysNameTheSameFolder_ListItOnce()
    {
        // Arrange: an install can leave the same folder under two keys, spelled in another case.
        string installFolder = Path.Combine(_root, "Custom LOTRO");
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\StandingStoneGames\The Lord of the Rings Online", "InstallLocation")] = installFolder;
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\StandingStoneGames\The Lord of the Rings Online", "InstallLocation")] = installFolder.ToUpperInvariant();
        string gameFile = CreateGame(installFolder);

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
    }

    [Fact]
    public void LocateAll_ALibraryListedTwice_IsCheckedOnce()
    {
        // Arrange: the list names the same library twice, in another case and with a trailing separator.
        string library = Path.Combine(_root, "SteamLibrary");
        WriteLibraryList(DefaultSteamFolder, library, library.ToUpperInvariant() + @"\");
        string gameFile = CreateGame(Path.Combine(library, "steamapps", "common", SteamGameFolder));

        // Act
        Locator().LocateAll();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked && entry.Message.Contains(gameFile, StringComparison.OrdinalIgnoreCase)).ShouldBe(1);
    }

    [Fact]
    public void LocateAll_ALibraryListThatCannotBeRead_IsLoggedWithTheWindowsErrorAndTheSearchGoesOn()
    {
        // Arrange: Windows refuses to open a folder as a file, so a folder in the list's place cannot be read.
        string listFile = Path.Combine(DefaultSteamFolder, "steamapps", "libraryfolders.vdf");
        Directory.CreateDirectory(listFile);
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFileUnreadable).ShouldHaveSingleItem()
            .Message.ShouldStartWith($"Game search could not read {listFile}: UnauthorizedAccessException 0x80070005");
    }

    [Fact]
    public void LocateAll_ALibraryListNestedTooDeep_IsRefusedWithAWarningAndTheSearchGoesOn()
    {
        // Arrange
        int depth = SteamLibraryReader.MaxDepth + 1;
        WriteText(Path.Combine(DefaultSteamFolder, "steamapps", "libraryfolders.vdf"),
            string.Concat(Enumerable.Repeat("\"k\" { ", depth)) + string.Concat(Enumerable.Repeat("} ", depth)));
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFileRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldContain($"nests deeper than {SteamLibraryReader.MaxDepth} levels");
    }

    [Fact]
    public void LocateAll_ExactlyTwentyFoldersGivenUp_ListsEachAndNoCountLine()
    {
        // Arrange: twenty is the cap, so nothing is left to count.
        _scan = root => EmptyWalk(Enumerable.Range(1, 20)
            .Select(number => new GivenUpFolder(Path.Combine(root, $"broken-{number}"), new FileSystemProblem(nameof(IOException), 5, "Access is denied.")))
            .ToArray());

        // Act
        Locator().LocateAll();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.FolderGivenUp).ShouldBe(20);
        Log.ShouldNotContain(entry => entry.EventId.Id == WindowsEventIds.MoreFoldersGivenUp);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\u001B")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void LocateAll_AFullLocalLibraryPathWithALineBreak_IsRefusedAndNeverWrittenRaw(string lineBreak)
    {
        // Arrange: the root is a real local drive, so only the line break makes the path unusable.
        string library = Path.Combine(_root, "SteamLibrary") + lineBreak + "12:00:00.000 [WRN] forged line";
        WriteLibraryList(DefaultSteamFolder, library);

        // Act
        Locator().LocateAll();

        // Assert
        Log.ShouldNotContain(entry => entry.Message.Contains(lineBreak));
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ShouldHaveSingleItem()
            .Message.ShouldContain("?12:00:00.000 [WRN] forged line");
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\u001B")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void LocateAll_ASteamPathWithALineBreakOnALocalDrive_IsRefusedAndNeverWrittenRaw(string lineBreak)
    {
        // Arrange: any program of the player can write this value.
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = Path.Combine(_root, "Steam") + lineBreak + "12:00:00.000 [WRN] forged line";

        // Act
        Locator().LocateAll();

        // Assert
        Log.ShouldNotContain(entry => entry.Message.Contains(lineBreak));
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFolderRefused).ShouldHaveSingleItem()
            .Message.ShouldContain("Steam?12:00:00.000");
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\u001B")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void LocateAll_ARegistryInstallFolderWithALineBreak_NeverWritesItRawIntoTheCheckedLine(string lineBreak)
    {
        // Arrange: LocalPath never sees a registry install folder, so only the "checked" line keeps its line break out.
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\StandingStoneGames\The Lord of the Rings Online", "InstallLocation")] = Path.Combine(_root, "LOTRO") + lineBreak + "12:00:00.000 [WRN] forged line";

        // Act
        Locator().LocateAll();

        // Assert
        Log.ShouldNotContain(entry => entry.Message.Contains(lineBreak));
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked && entry.Message.Contains("LOTRO?12:00:00.000 [WRN] forged line"));
    }

    [Fact]
    public void LocateAll_ALibraryPathLongerThanWindowsAllows_IsRefusedWithAWarning()
    {
        // Arrange: .NET refuses to make such a path full, and the list is input any account may write.
        WriteLibraryList(DefaultSteamFolder, Path.Combine(_root, new string('a', 40_000)));

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldContain("… (characters cut: ");
        refusal.Message.Length.ShouldBeLessThan(1000);
    }

    [Fact]
    public void LocateAll_AManifestNamingADevice_IsRefusedWithAWarningAndNeverChecked()
    {
        // Arrange: Windows reads the folder name NUL as its null device, so the joined path is not a folder at all.
        string library = Path.Combine(_root, "SteamLibrary");
        WriteLibraryList(DefaultSteamFolder, library);
        WriteManifest(library, "NUL");

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamGameFolderRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldBe($"Game search refused the game folder NUL in the Steam library {library}, because Windows does not read it as a folder on a local drive or it holds a character that cannot be logged");
        Log.ShouldNotContain(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked && entry.Message.Contains("NUL"));
    }

    [Theory]
    [InlineData(DriveType.Fixed, true)]
    [InlineData(DriveType.Removable, true)]
    [InlineData(DriveType.CDRom, false)]
    [InlineData(DriveType.Ram, false)]
    [InlineData(DriveType.Unknown, false)]
    [InlineData(DriveType.NoRootDirectory, false)]
    [InlineData(DriveType.Network, false)]
    public void LocateAll_ALibraryOnADriveOfEachType_IsTouchedOnlyOnAFixedOrRemovableOne(DriveType type, bool touched)
    {
        // Arrange: a Steam library on a USB drive or an SD card is common; nothing else counts as local.
        _drives.Add(new SearchDrive(@"Q:\", type, () => false, @"Q:\"));
        WriteLibraryList(DefaultSteamFolder, @"Q:\SteamLibrary");
        _scan = _ => EmptyWalk();

        // Act
        Locator().LocateAll();

        // Assert
        Log.Any(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked && entry.Message.Contains(@"Q:\SteamLibrary\steamapps\common")).ShouldBe(touched);
        Log.Any(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused && entry.Level == LogLevel.Warning).ShouldBe(!touched);
    }

    [Fact]
    public void LocateAll_TheSteamFolderOnARemovableDrive_IsFoundAsSteam()
    {
        // Arrange
        _drives.Clear();
        _drives.Add(new SearchDrive(TempDrive, DriveType.Removable, () => throw new InvalidOperationException("never asked"), ScanRoot));
        string steamFolder = Path.Combine(_root, "Steam");
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = steamFolder;
        string gameFile = CreateGame(Path.Combine(steamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.Steam);
    }

    [Fact]
    public void LocateAll_NothingInTheKnownPlaces_ReportsTheScanAndEachDriveAsProgress()
    {
        // Arrange: the CLI console shows these two lines and none of the search's log lines below Warning.
        List<string> progress = [];

        // Act
        Locator().LocateAll(progress.Add);

        // Assert
        progress.ShouldBe(["No installation found in standard locations. Scanning drives...", $"Scanning {TempDrive} for LOTRO installation..."]);
    }

    [Fact]
    public void LocateAll_AGameInAKnownPlace_ReportsNoProgress()
    {
        // Arrange
        CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));
        List<string> progress = [];

        // Act
        Locator().LocateAll(progress.Add);

        // Assert
        progress.ShouldBeEmpty();
    }

    [Fact]
    public void LocateAll_AGameOnlyInTheDataFolder_IsFoundAndNeedsThePlayersYes()
    {
        // Arrange: the tool can be started from any folder, so data\ there is not a known install (ADR-0069 §2).
        string gameFile = CreateGame(Path.Combine(_root, "data"));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.LocalFallback);
        location.DisplayName.ShouldBe("Local (data/)");
        location.NeedsConfirmation.ShouldBeTrue();
        _scannedRoots.ShouldBe([ScanRoot]);
    }

    [Fact]
    public void LocateAll_AFolderGivenUpWithALineBreakInItsNameOrMessage_NeverWritesItRaw()
    {
        // Arrange: any account can make a folder, and Windows' message is printed in the same line.
        string folder = Path.Combine(ScanRoot, "broken\u2028[WRN] forged line");
        _scan = _ => EmptyWalk(new GivenUpFolder(folder, new FileSystemProblem(nameof(IOException), 5, "Access is denied.\n12:00:00.000 [WRN] forged line")));

        // Act
        Locator().LocateAll();

        // Assert
        Log.ShouldNotContain(entry => entry.Message.Contains('\u2028') || entry.Message.Contains('\n'));
        CapturingLoggerFactory.LogEntry givenUp = Log.Where(entry => entry.EventId.Id == WindowsEventIds.FolderGivenUp).ShouldHaveSingleItem();
        givenUp.Message.ShouldContain("broken?[WRN] forged line");
        givenUp.Message.ShouldEndWith("Access is denied.?12:00:00.000 [WRN] forged line");
    }

    [Fact]
    public void LocateAll_ARealGameFolderWithALineBreakInItsName_IsFoundAndNeverWrittenRaw()
    {
        // Arrange: Windows lets any account make a folder whose name holds U+2028.
        string gameFile = CreateGame(Path.Combine(ScanRoot, "LOTRO\u2028[WRN] forged line"));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.ShouldNotContain(entry => entry.Message.Contains('\u2028'));
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked && entry.Message.Contains("LOTRO?[WRN] forged line"));
    }

    [Fact]
    public void LocateAll_ASteamFolderLongerThanTheLogCap_IsCutInEveryLogLine()
    {
        // Arrange: a real local folder can be thousands of characters long, and any program of the player can name it in the registry.
        string steamFolder = Path.Combine([_root, .. Enumerable.Repeat(new string('s', 200), 15)]);
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = steamFolder;
        WriteLibraryList(steamFolder, steamFolder);
        Directory.CreateDirectory(Path.Combine(steamFolder, "steamapps", "appmanifest_212500.acf"));

        // Act
        Locator().LocateAll();

        // Assert
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamFolderFound && entry.Message.Contains("… (characters cut: "));
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryListRead);
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamFileUnreadable);
        Log.ShouldAllBe(entry => entry.Message.Length < 3 * LogSafeText.MaxPrintedLength);
    }

    [Fact]
    public void LocateAll_AManifestFolderNameLongerThanWindowsAllows_IsCutInEveryLogLine()
    {
        // Arrange: the manifest is input any account may write, and its folder name goes into two log lines.
        string library = Path.Combine(_root, "SteamLibrary");
        WriteLibraryList(DefaultSteamFolder, library);
        WriteManifest(library, new string('a', 40_000));

        // Act
        Locator().LocateAll();

        // Assert
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamManifestRead);
        Log.ShouldContain(entry => entry.EventId.Id == WindowsEventIds.SteamGameFolderRefused);
        Log.ShouldAllBe(entry => entry.Message.Length < 3 * LogSafeText.MaxPrintedLength);
    }

    [Fact]
    public void LocateAll_AManifestInALibraryLongerThanTheLogCap_CutsItsPathAndItsFolderName()
    {
        // Arrange: a real library folder of about 700 characters, and a manifest whose folder name is far too long.
        string library = Path.Combine([_root, .. Enumerable.Repeat(new string('l', 200), 3), "SteamLibrary"]);
        WriteLibraryList(DefaultSteamFolder, library);
        WriteManifest(library, new string('a', 40_000));

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry manifest = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamManifestRead).ShouldHaveSingleItem();
        (manifest.Message.Split("… (characters cut: ").Length - 1).ShouldBe(2);
    }

    [Fact]
    public void LocateAll_ARefusedGameFolderInALibraryLongerThanTheLogCap_CutsTheNameAndTheLibrary()
    {
        // Arrange
        string library = Path.Combine([_root, .. Enumerable.Repeat(new string('l', 200), 3), "SteamLibrary"]);
        WriteLibraryList(DefaultSteamFolder, library);
        WriteManifest(library, new string('a', 40_000));

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamGameFolderRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        (refusal.Message.Split("… (characters cut: ").Length - 1).ShouldBe(2);
    }

    [Fact]
    public void LocateAll_AnOrdinarySteamInstallInASecondLibrary_IsFoundAndLogsNoWarning()
    {
        // Arrange: what Steam writes on a real PC: its folder in lower case with forward slashes in HKCU, a list
        // that names its own folder and a second library, and a manifest there with Steam's usual folder name.
        string steamFolder = Path.Combine(_root, "Steam");
        string library = Path.Combine(_root, "Games", "SteamLibrary");
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = steamFolder.ToLowerInvariant().Replace('\\', '/');
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")] = steamFolder;
        WriteLibraryList(steamFolder, steamFolder, library);
        WriteManifest(library, SteamGameFolder);
        string gameFile = CreateGame(Path.Combine(library, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.NeedsConfirmation.ShouldBeFalse();
        Log.ShouldNotContain(entry => entry.Level >= LogLevel.Warning);
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.SteamFolderFound).ShouldBe(2);
        _scannedRoots.ShouldBeEmpty();
    }

    [Fact]
    public void LocateAll_AManifestNamingSteamsUsualFolderInAnotherCase_ChecksThatPlaceOnce()
    {
        // Arrange: a real install has a manifest, and it names the folder the search tries anyway.
        string library = Path.Combine(_root, "SteamLibrary");
        WriteLibraryList(DefaultSteamFolder, library);
        WriteManifest(library, SteamGameFolder.ToUpperInvariant());
        CreateGame(Path.Combine(library, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Source.ShouldBe(DatFileSource.Steam);
        string placesInTheLibrary = Path.Combine(library, "steamapps", "common");
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked && entry.Message.Contains(placesInTheLibrary, StringComparison.OrdinalIgnoreCase)).ShouldBe(2);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void LocateAll_ARegistryReadThatFailsWithAnotherWindowsError_IsLoggedAndTheSearchGoesOn(Type exceptionType)
    {
        // Arrange: a refused read comes as UnauthorizedAccessException, a key marked for deletion as IOException.
        Exception failure = exceptionType == typeof(IOException)
            ? new IOException("Illegal operation attempted on a registry key that has been marked for deletion.")
            : new UnauthorizedAccessException("Access to the registry key is denied.");
        Func<RegistryHive, string, string, string?> failingRegistry = (_, _, _) => throw failure;
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator(failingRegistry).LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.RegistryUnreadable && entry.Level == LogLevel.Warning).ShouldBe(11);
    }

    [Fact]
    public void LocateAll_DrivesThatWindowsRefusesToList_AreLoggedAndTheKnownPlacesAreStillChecked()
    {
        // Arrange
        string installFolder = Path.Combine(_root, "Custom LOTRO");
        _registry[(RegistryHive.LocalMachine, @"SOFTWARE\StandingStoneGames\The Lord of the Rings Online", "GameFolder")] = installFolder;
        string gameFile = CreateGame(installFolder);
        _listDrives = () => throw new UnauthorizedAccessException("Access is denied.");

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.Where(entry => entry.Level >= LogLevel.Warning).ShouldHaveSingleItem().EventId.Id.ShouldBe(WindowsEventIds.DrivesUnlisted);
    }

    [Fact]
    public void LocateAll_ARemovableDrive_IsLeftOutOfTheScanAndLogged()
    {
        // Arrange: a Steam library may sit on a USB drive, but the scan walks fixed drives only.
        string usbRoot = Path.Combine(_root, "usb");
        CreateGame(Path.Combine(usbRoot, "LOTRO"));
        _drives.Add(new SearchDrive(@"U:\", DriveType.Removable, () => true, usbRoot));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.IsFailure.ShouldBeTrue();
        _scannedRoots.ShouldBe([ScanRoot]);
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.DriveNotFixed).ShouldHaveSingleItem()
            .Message.ShouldBe("Game search leaves out drive U:\\: it is a Removable drive, not a fixed one");
    }

    [Theory]
    [InlineData(@"\")]
    [InlineData("/")]
    public void LocateAll_ALibraryOnAMadeUpHostWithATilde_IsRefusedWithoutLookingForTheHost(string separator)
    {
        // Arrange: Path.GetFullPath asks a host about a name with '~', and Windows reads '/' as '\'.
        // A warm-up run first, so the timing is the lookup.
        Locator().LocateAll();
        WriteLibraryList(DefaultSteamFolder, string.Join(separator, string.Empty, string.Empty, NewHostName(), "share", "Lib~1"));

        // Act
        Stopwatch watch = Stopwatch.StartNew();
        Locator().LocateAll();
        watch.Stop();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused && entry.Level == LogLevel.Warning).ShouldBe(1);
        watch.ElapsedMilliseconds.ShouldBeLessThan(QuickMilliseconds, $"the search took {watch.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData(@"\")]
    [InlineData("/")]
    public void LocateAll_ASteamPathOnAMadeUpHostWithATilde_IsRefusedWithoutLookingForTheHost(string separator)
    {
        // Arrange: any program of the player can write this value, and Steam itself writes it with '/'.
        Locator().LocateAll();
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] =
            string.Join(separator, string.Empty, string.Empty, NewHostName(), "share", "Steam~1");

        // Act
        Stopwatch watch = Stopwatch.StartNew();
        Locator().LocateAll();
        watch.Stop();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.SteamFolderRefused && entry.Level == LogLevel.Warning).ShouldBe(1);
        watch.ElapsedMilliseconds.ShouldBeLessThan(QuickMilliseconds, $"the search took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void LocateAll_ALocalLibraryWithATildeInItsName_IsStillFound()
    {
        // Arrange: a tilde is an ordinary character of a folder name.
        string library = Path.Combine(_root, "Steam~Library");
        WriteLibraryList(DefaultSteamFolder, library);
        string gameFile = CreateGame(Path.Combine(library, "steamapps", "common", SteamGameFolder));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.Value.ShouldHaveSingleItem().Path.ShouldBe(gameFile);
        Log.ShouldNotContain(entry => entry.Level >= LogLevel.Warning);
    }

    [Fact]
    public void LocateAll_ALibraryOnADriveThatIsNotListed_IsRefusedWithAWarningAndNeverChecked()
    {
        // Arrange: Steam's list still names a library on a USB drive that is unplugged now.
        char unlistedLetter = char.ToUpperInvariant(TempDrive[0]) == 'Q' ? 'R' : 'Q';
        string library = $@"{unlistedLetter}:\SteamLibrary";
        WriteLibraryList(DefaultSteamFolder, library);

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldContain(library);
        Log.ShouldNotContain(entry => entry.Message.Contains($@"{library}\steamapps"));
    }

    [Fact]
    public void LocateAll_ASteamPathOnADriveThatIsNotListed_IsRefusedWithAWarningAndNeverRead()
    {
        // Arrange: Steam itself sat on a drive that is gone, and its registry value stayed.
        char unlistedLetter = char.ToUpperInvariant(TempDrive[0]) == 'Q' ? 'R' : 'Q';
        string steamFolder = $"{unlistedLetter}:/steam";
        _registry[(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")] = steamFolder;

        // Act
        Locator().LocateAll();

        // Assert
        CapturingLoggerFactory.LogEntry refusal = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamFolderRefused).ShouldHaveSingleItem();
        refusal.Level.ShouldBe(LogLevel.Warning);
        refusal.Message.ShouldContain(steamFolder);
        Log.ShouldNotContain(entry => entry.Message.Contains($@"{unlistedLetter}:\steam\steamapps"));
    }

    [Fact]
    public void LocateAll_AShortNameOfALibraryWhoseLongNameHoldsALineBreak_IsRefusedAndNeverWrittenRaw()
    {
        // Arrange: Path.GetFullPath turns the short name back into the long one, so the check runs on both.
        string library = Path.Combine(_root, "Library\u2028[WRN] forged line");
        CreateGame(Path.Combine(library, "steamapps", "common", SteamGameFolder));
        WriteLibraryList(DefaultSteamFolder, ShortPathName.For(library));

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        result.IsFailure.ShouldBeTrue();
        Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        Log.ShouldNotContain(entry => entry.Message.Contains('\u2028'));
    }

    [Fact]
    public void LocateAll_ALibraryListLongerThanTheCap_ChecksOnlyTheFirstOnesAndWarnsOnce()
    {
        // Arrange: any account can write the list, so a long one must not flood the log or hold the search.
        string[] libraries = Enumerable.Range(1, 70).Select(number => $"library-{number}").ToArray();
        WriteLibraryList(DefaultSteamFolder, libraries);

        // Act
        Locator().LocateAll();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ShouldBe(64);
        CapturingLoggerFactory.LogEntry cut = Log.Where(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryListCut).ShouldHaveSingleItem();
        cut.Level.ShouldBe(LogLevel.Warning);
        cut.Message.ShouldStartWith("Game search checks only the first 64 of the 70 libraries that ");
    }

    [Fact]
    public void LocateAll_DrivesThatCannotBeListedAndAGameInTheDefaultSteamFolder_FindsItAsSteam()
    {
        // Arrange: the default Steam folder comes from Windows itself, so it needs no drive list.
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));
        _listDrives = () => throw new IOException("The device is not ready.");

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.Steam);
        Log.Where(entry => entry.Level >= LogLevel.Warning).ShouldHaveSingleItem().EventId.Id.ShouldBe(WindowsEventIds.DrivesUnlisted);
    }

    [Fact]
    public void LocateAll_ALibraryListOfExactlyTheCap_ChecksEachLibraryAndLogsNoCut()
    {
        // Arrange: a list at the cap is checked whole, so the search must not say it cut the list.
        string[] libraries = Enumerable.Range(1, 64).Select(number => $"library-{number}").ToArray();
        WriteLibraryList(DefaultSteamFolder, libraries);

        // Act
        Locator().LocateAll();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryRefused).ShouldBe(64);
        Log.ShouldNotContain(entry => entry.EventId.Id == WindowsEventIds.SteamLibraryListCut);
    }

    [Fact]
    public void LocateAll_ASteamListThatNamesItsOwnFolder_ChecksThatFolderOnce()
    {
        // Arrange: Steam's list always names Steam's own folder as well.
        WriteLibraryList(DefaultSteamFolder, DefaultSteamFolder);
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", SteamGameFolder));

        // Act
        Locator().LocateAll();

        // Assert
        Log.Count(entry => entry.EventId.Id == WindowsEventIds.GameFilePlaceChecked && entry.Message.Contains(gameFile, StringComparison.OrdinalIgnoreCase)).ShouldBe(1);
    }

    [Fact]
    public void LocateAll_DrivesThatCannotBeListedAndAGameUnderTheOldFolderNameInTheDefaultSteamFolder_FindsItAsSteam()
    {
        // Arrange
        string gameFile = CreateGame(Path.Combine(DefaultSteamFolder, "steamapps", "common", "The Lord of the Rings Online"));
        _listDrives = () => throw new IOException("The device is not ready.");

        // Act
        Result<IReadOnlyList<DatFileLocation>> result = Locator().LocateAll();

        // Assert
        DatFileLocation location = result.Value.ShouldHaveSingleItem();
        location.Path.ShouldBe(gameFile);
        location.Source.ShouldBe(DatFileSource.Steam);
        location.DisplayName.ShouldBe("Steam");
    }

    public DatFileLocatorTests()
    {
        Directory.CreateDirectory(ScanRoot);
        _drives.Add(new SearchDrive(TempDrive, DriveType.Fixed, () => true, ScanRoot));
        _listDrives = () => _drives;
    }

    /// <summary>New each time and at most 15 characters, so no cache answers and Windows also asks the local network.</summary>
    private static string NewHostName() => $"P{Guid.NewGuid():N}"[..15];

    private static GameFileWalkResult EmptyWalk(params GivenUpFolder[] givenUp) => new([], 1, 0, 0, 0, givenUp);

    private static string CreateGame(string folder)
    {
        Directory.CreateDirectory(folder);
        string gameFile = Path.Combine(folder, GameFile);
        File.WriteAllText(gameFile, "game");
        return gameFile;
    }

    private static void WriteLibraryList(string steamFolder, params string[] libraries)
    {
        string entries = string.Concat(libraries.Select((library, index) => $"\"{index}\" {{ \"path\" \"{library.Replace(@"\", @"\\")}\" }} "));
        WriteText(Path.Combine(steamFolder, "steamapps", "libraryfolders.vdf"), $"\"libraryfolders\" {{ {entries}}}");
    }

    private static void WriteManifest(string library, string installdir) =>
        WriteText(Path.Combine(library, "steamapps", "appmanifest_212500.acf"), $"\"AppState\" {{ \"appid\" \"212500\" \"installdir\" \"{installdir}\" }}");

    private static void WriteText(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private DatFileLocator Locator(Func<RegistryHive, string, string, string?>? readRegistry = null) =>
        new(
            new GameSearchPlaces(
                Path.Combine(_root, "ssg", GameFile),
                DefaultSteamFolder,
                Path.Combine(_root, "data", GameFile),
                readRegistry ?? ((hive, key, value) => _registry.GetValueOrDefault((hive, key, value))),
                () => _listDrives(),
                root =>
                {
                    _scannedRoots.Add(root);
                    return _scan(root);
                }),
            new Logger<DatFileLocator>(_loggerFactory));
}

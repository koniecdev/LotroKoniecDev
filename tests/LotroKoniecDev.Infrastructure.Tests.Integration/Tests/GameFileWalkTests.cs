using LotroKoniecDev.Infrastructure.GameSearch;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The drive scan's walk (#1682): on real folders for what it finds, and over a stand-in listing for the
/// errors, because no real folder can be made to fail with any Windows error.
/// </summary>
public sealed class GameFileWalkTests : IDisposable
{
    private const string GameFile = "client_local_English.dat";

    private const int ErrorCantResolveFilename = unchecked((int)0x80070780);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-walk-tests-{Guid.NewGuid():N}");
    private readonly Dictionary<string, Func<IEnumerable<FolderEntry>>> _listings = [];

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Walk_AGameFolderRightUnderTheRoot_FindsTheGameFile()
    {
        // Arrange: the case of 2026-12-13, a game in D:\LOTRO that is not a Steam install.
        string gameFile = Create(Path.Combine(_root, "LOTRO", GameFile));
        Create(Path.Combine(_root, "Other", "notes.txt"));

        // Act
        GameFileWalkResult result = new GameFileWalk().Walk(_root, GameFile);

        // Assert
        result.Hits.ShouldBe([gameFile]);
    }

    [Fact]
    public void Walk_GameFilesDeepDownAndInOtherCase_FindsEachOne()
    {
        // Arrange
        string deep = Create(Path.Combine(_root, "a", "b", "c", "d", GameFile));
        string upperCase = Create(Path.Combine(_root, "x", "CLIENT_LOCAL_ENGLISH.DAT"));
        Create(Path.Combine(_root, "x", "client_local_English.dat.bak"));

        // Act
        GameFileWalkResult result = new GameFileWalk().Walk(_root, GameFile);

        // Assert
        result.Hits.Order(StringComparer.Ordinal).ShouldBe(new[] { deep, upperCase }.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Walk_RealFolders_CountsEveryFolderItRead()
    {
        // Arrange
        Directory.CreateDirectory(Path.Combine(_root, "a", "b"));
        Directory.CreateDirectory(Path.Combine(_root, "c"));

        // Act
        GameFileWalkResult result = new GameFileWalk().Walk(_root, GameFile);

        // Assert
        result.FoldersRead.ShouldBe(4);
        result.Hits.ShouldBeEmpty();
        result.GivenUp.ShouldBeEmpty();
    }

    [Fact]
    public void Walk_AFolderThatFailsToList_SkipsOnlyThatFolder()
    {
        // Arrange
        string broken = Path.Combine(_root, "broken");
        string next = Path.Combine(_root, "next");
        string gameFile = Path.Combine(next, GameFile);
        _listings[_root] = () => [Folder(broken), Folder(next)];
        _listings[broken] = () => throw new IOException("The file cannot be accessed by the system.", ErrorCantResolveFilename);
        _listings[next] = () => [FileEntry(gameFile)];

        // Act
        GameFileWalkResult result = Walk();

        // Assert
        result.Hits.ShouldBe([gameFile]);
        GivenUpFolder givenUp = result.GivenUp.ShouldHaveSingleItem();
        givenUp.Folder.ShouldBe(broken);
        givenUp.Problem.ShouldBe(new FileSystemProblem(nameof(IOException), ErrorCantResolveFilename, "The file cannot be accessed by the system."));
        result.FoldersRead.ShouldBe(2);
    }

    [Fact]
    public void Walk_AFolderThatRefusesAccess_IsCountedNotGivenUp()
    {
        // Arrange: drive C has many folders a player may not read, and none of them is worth a log line.
        string locked = Path.Combine(_root, "locked");
        _listings[_root] = () => [Folder(locked)];
        _listings[locked] = () => throw new UnauthorizedAccessException("Access to the path is denied.");

        // Act
        GameFileWalkResult result = Walk();

        // Assert
        result.FoldersRefused.ShouldBe(1);
        result.GivenUp.ShouldBeEmpty();
    }

    [Fact]
    public void Walk_AListingThatWindowsAborts_IsGivenUp()
    {
        // Arrange: Windows error 995 reaches .NET as OperationCanceledException.
        string aborted = Path.Combine(_root, "aborted");
        _listings[_root] = () => [Folder(aborted)];
        _listings[aborted] = () => throw new OperationCanceledException();

        // Act
        GameFileWalkResult result = Walk();

        // Assert
        result.GivenUp.ShouldHaveSingleItem().Folder.ShouldBe(aborted);
    }

    [Fact]
    public void Walk_AListingThatFailsPartWay_KeepsTheSubfoldersItReturned()
    {
        // Arrange
        string partial = Path.Combine(_root, "partial");
        string seen = Path.Combine(partial, "seen");
        string gameFile = Path.Combine(seen, GameFile);
        _listings[_root] = () => [Folder(partial)];
        _listings[partial] = () => ListThenFail(Folder(seen));
        _listings[seen] = () => [FileEntry(gameFile)];

        // Act
        GameFileWalkResult result = Walk();

        // Assert
        result.Hits.ShouldBe([gameFile]);
        result.GivenUp.ShouldHaveSingleItem().Folder.ShouldBe(partial);
    }

    [Fact]
    public void Walk_AFolderLink_IsCountedAndNotEntered()
    {
        // Arrange: a junction that points back up would never end, and #1719's guard refuses some links.
        string link = Path.Combine(_root, "link");
        _listings[_root] = () => [Folder(link, FileAttributes.Directory | FileAttributes.ReparsePoint)];
        _listings[link] = () => throw new InvalidOperationException("a link must not be listed");

        // Act
        GameFileWalkResult result = Walk();

        // Assert
        result.LinksSkipped.ShouldBe(1);
        result.FoldersRead.ShouldBe(1);
    }

    [Fact]
    public void Walk_ASystemFolder_IsCountedAndNotEntered()
    {
        // Arrange
        string system = Path.Combine(_root, "System Volume Information");
        _listings[_root] = () => [Folder(system, FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System)];
        _listings[system] = () => throw new InvalidOperationException("a system folder must not be listed");

        // Act
        GameFileWalkResult result = Walk();

        // Assert
        result.SystemFoldersSkipped.ShouldBe(1);
        result.FoldersRead.ShouldBe(1);
    }

    [Fact]
    public void Walk_AHiddenFolder_IsEntered()
    {
        // Arrange
        string hidden = Path.Combine(_root, "hidden");
        string gameFile = Path.Combine(hidden, GameFile);
        _listings[_root] = () => [Folder(hidden, FileAttributes.Directory | FileAttributes.Hidden)];
        _listings[hidden] = () => [FileEntry(gameFile)];

        // Act
        GameFileWalkResult result = Walk();

        // Assert
        result.Hits.ShouldBe([gameFile]);
    }

    [Fact]
    public void Walk_AnExceptionThatIsNotAFolderError_IsNotSwallowed()
    {
        // Arrange: a bug is not a folder to skip; the hosts log it (#1672).
        _listings[_root] = () => throw new InvalidOperationException("a bug");

        // Act
        Action walk = () => Walk();

        // Assert
        walk.ShouldThrow<InvalidOperationException>();
    }

    private static FolderEntry Folder(string path, FileAttributes attributes = FileAttributes.Directory) =>
        new(path, IsFolder: true, attributes);

    private static FolderEntry FileEntry(string path) => new(path, IsFolder: false, FileAttributes.Normal);

    private static IEnumerable<FolderEntry> ListThenFail(FolderEntry first)
    {
        yield return first;
        throw new IOException("The specified network name is no longer available.", unchecked((int)0x80070040));
    }

    private static string Create(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "game");
        return file;
    }

    private GameFileWalkResult Walk() =>
        new GameFileWalk((folder, _) => _listings.TryGetValue(folder, out Func<IEnumerable<FolderEntry>>? list) ? list() : [])
            .Walk(_root, GameFile);
}

using LotroKoniecDev.Infrastructure.GameSearch;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>Steam's library list while another program holds it open, which needs Windows file sharing (#1682).</summary>
public sealed class SteamLibraryReaderTests : IDisposable
{
    private const int SharingViolation = unchecked((int)0x80070020);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-steam-reader-windows-tests-{Guid.NewGuid():N}");

    private string LibraryListFile => Path.Combine(_root, "steamapps", "libraryfolders.vdf");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void ReadLibraries_WhileAnotherProgramHoldsTheListOpenForWriting_StillReadsIt()
    {
        // Arrange: Steam can have its list open for writing while the search reads it.
        WriteList();
        using FileStream held = new(LibraryListFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        // Act
        SteamLibraryList list = new SteamLibraryReader().ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Read);
        list.Libraries.ShouldBe([@"D:\SteamLibrary"]);
    }

    [Fact]
    public void ReadLibraries_WhileAnotherProgramHoldsTheListAndSharesNothing_IsUnreadableWithTheSharingError()
    {
        // Arrange: a program that shares nothing makes Windows answer with a plain IOException, not "access denied".
        WriteList();
        using FileStream held = new(LibraryListFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        SteamLibraryList list = new SteamLibraryReader().ReadLibraries(_root);

        // Assert
        list.Status.ShouldBe(SteamFileStatus.Unreadable);
        list.Libraries.ShouldBeEmpty();
        FileSystemProblem problem = list.Problem.ShouldNotBeNull();
        problem.ExceptionType.ShouldBe(nameof(IOException));
        problem.HResult.ShouldBe(SharingViolation);
    }

    private void WriteList()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LibraryListFile)!);
        File.WriteAllText(LibraryListFile, "\"libraryfolders\" { \"1\" { \"path\" \"D:\\\\SteamLibrary\" } }");
    }
}

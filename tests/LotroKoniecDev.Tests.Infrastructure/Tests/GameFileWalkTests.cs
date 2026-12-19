using System.Diagnostics;
using LotroKoniecDev.Infrastructure.GameSearch;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The drive scan's walk on real Windows folders (#1682): the cross-platform suite drives its rules through a
/// stand-in listing, and only here does the real listing meet a junction or a folder marked System.
/// </summary>
public sealed class GameFileWalkTests : IDisposable
{
    private const string GameFile = "client_local_English.dat";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-walk-windows-tests-{Guid.NewGuid():N}");
    private readonly List<string> _junctions = [];
    private readonly List<string> _markedFolders = [];

    public void Dispose()
    {
        foreach (string junction in _junctions.Where(Directory.Exists))
        {
            Directory.Delete(junction);
        }

        foreach (string folder in _markedFolders.Where(Directory.Exists))
        {
            File.SetAttributes(folder, FileAttributes.Directory);
        }

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Walk_ARealJunction_IsCountedAndNotEntered()
    {
        // Arrange: any account can make a junction, with no admin rights. It points sideways, never back up,
        // so a walk that wrongly enters it still ends.
        string gameFile = CreateGame(Path.Combine(_root, "real", "LOTRO"));
        MakeJunction(Path.Combine(_root, "link"), Path.Combine(_root, "real"));

        // Act
        GameFileWalkResult result = new GameFileWalk().Walk(_root, GameFile);

        // Assert
        result.Hits.ShouldBe([gameFile]);
        result.LinksSkipped.ShouldBe(1);
    }

    [Fact]
    public void Walk_ARealFolderMarkedSystem_IsCountedAndNotEntered()
    {
        // Arrange
        string system = Path.Combine(_root, "system");
        CreateGame(system);
        Mark(system, FileAttributes.Directory | FileAttributes.System | FileAttributes.Hidden);

        // Act
        GameFileWalkResult result = new GameFileWalk().Walk(_root, GameFile);

        // Assert
        result.Hits.ShouldBeEmpty();
        result.SystemFoldersSkipped.ShouldBe(1);
    }

    [Fact]
    public void Walk_ARealHiddenFolder_IsEntered()
    {
        // Arrange
        string hidden = Path.Combine(_root, "hidden");
        string gameFile = CreateGame(hidden);
        Mark(hidden, FileAttributes.Directory | FileAttributes.Hidden);

        // Act
        GameFileWalkResult result = new GameFileWalk().Walk(_root, GameFile);

        // Assert
        result.Hits.ShouldBe([gameFile]);
    }

    public GameFileWalkTests()
    {
        Directory.CreateDirectory(_root);
    }

    private static string CreateGame(string folder)
    {
        Directory.CreateDirectory(folder);
        string gameFile = Path.Combine(folder, GameFile);
        File.WriteAllText(gameFile, "game");
        return gameFile;
    }

    /// <summary>.NET makes only symbolic links, which need admin rights or Developer Mode; a junction needs neither.</summary>
    private void MakeJunction(string link, string target)
    {
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        using Process process = Process.Start(new ProcessStartInfo(Path.Combine(system, "cmd.exe"), $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.ShouldBe(0, output);
        _junctions.Add(link);
    }

    private void Mark(string folder, FileAttributes attributes)
    {
        File.SetAttributes(folder, attributes);
        _markedFolders.Add(folder);
    }
}

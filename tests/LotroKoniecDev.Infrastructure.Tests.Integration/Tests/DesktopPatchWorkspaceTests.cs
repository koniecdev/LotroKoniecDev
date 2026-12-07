using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The desktop app's copies of the translation file and its patch state, against the real filesystem
/// (#42). Every file the adapter writes stays in the data folder, never next to the player's file, and
/// each game file has its own working copy and version file.
/// </summary>
public sealed class DesktopPatchWorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-patch-workspace-tests-{Guid.NewGuid():N}");

    private string DataFolder => Path.Combine(_root, "data");

    private string PlayerFolder => Path.Combine(_root, "player");

    public void Dispose()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        // Windows refuses to delete a read-only file, and some tests make one on purpose.
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Constructor_AnyFolder_PutsTheDownloadUnderTheDataFolder()
    {
        // Act
        DesktopPatchWorkspace sut = new(DataFolder);

        // Assert
        sut.DownloadedTranslationFilePath.ShouldBe(Path.Combine(Path.GetFullPath(DataFolder), "download", "polish.txt"));
    }

    [Fact]
    public void FilesFor_AGameFile_PutsItsFilesTogetherInOneFolderUnderTheGamesFolder()
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);

        // Act
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));

        // Assert
        string gameFolder = Path.GetDirectoryName(files.WorkingTranslationFilePath)!;
        Path.GetDirectoryName(gameFolder).ShouldBe(Path.Combine(Path.GetFullPath(DataFolder), "games"));
        Path.GetFileName(gameFolder).ShouldMatch("^[0-9a-f]{16}$");
        Path.GetFileName(files.WorkingTranslationFilePath).ShouldBe("polish.txt");
        files.GameVersionFilePath.ShouldBe(Path.Combine(gameFolder, "last_known_game_version.txt"));
    }

    [Fact]
    public void FilesFor_TwoGameFiles_GivesEachItsOwnFolder()
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);

        // Act
        DesktopPatchFiles first = sut.FilesFor(GameFile("LOTRO"));
        DesktopPatchFiles second = sut.FilesFor(GameFile("LOTRO-copy"));

        // Assert
        Path.GetDirectoryName(second.WorkingTranslationFilePath)
            .ShouldNotBe(Path.GetDirectoryName(first.WorkingTranslationFilePath));
    }

    [Theory]
    [InlineData("lotro")]
    [InlineData("LoTrO")]
    public void FilesFor_TheSameGameFileInOtherLetterCase_GivesTheSameFolder(string folderInOtherCase)
    {
        // Arrange: Windows paths ignore case, so a second folder would start a second ledger.
        DesktopPatchWorkspace sut = new(DataFolder);

        // Act
        DesktopPatchFiles typed = sut.FilesFor(GameFile("LOTRO"));
        DesktopPatchFiles otherCase = sut.FilesFor(GameFile(folderInOtherCase));

        // Assert
        otherCase.ShouldBe(typed);
    }

    [Fact]
    public void FilesFor_APathWithDotSegments_GivesTheSameFolderAsTheFullPath()
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);
        string withDots = Path.Combine(_root, "other", "..", "LOTRO", "client_local_English.dat");

        // Act
        DesktopPatchFiles files = sut.FilesFor(withDots);

        // Assert
        files.ShouldBe(sut.FilesFor(GameFile("LOTRO")));
    }

    [Fact]
    public void UseTranslationFile_ThePlayersFile_CopiesItOverTheWorkingCopyAndWritesNothingBesideIt()
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        string playersFile = WritePlayersFile("polish.txt", "1||2||Nowy tekst||NULL||NULL||0||abc");
        WriteFile(files.WorkingTranslationFilePath, "old copy");

        // Act
        Result result = sut.UseTranslationFile(playersFile, files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.ReadAllText(files.WorkingTranslationFilePath).ShouldBe("1||2||Nowy tekst||NULL||NULL||0||abc");
        Directory.GetFiles(PlayerFolder).ShouldBe([playersFile]);
    }

    [Fact]
    public void UseTranslationFile_TheFirstTime_CreatesTheGameFilesFolder()
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        string playersFile = WritePlayersFile("polish.txt", "content");

        // Act
        Result result = sut.UseTranslationFile(playersFile, files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.Exists(files.WorkingTranslationFilePath).ShouldBeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(81_920)]
    [InlineData(81_921)]
    [InlineData(200_003)]
    public void UseTranslationFile_AFileOfAnySize_CopiesEveryByte(int length)
    {
        // Arrange: the lengths sit around the copy buffer's size and cross it more than once.
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        byte[] content = new byte[length];
        new Random(length).NextBytes(content);
        Directory.CreateDirectory(PlayerFolder);
        string playersFile = Path.Combine(PlayerFolder, "polish.txt");
        File.WriteAllBytes(playersFile, content);

        // Act
        Result result = sut.UseTranslationFile(playersFile, files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.ReadAllBytes(files.WorkingTranslationFilePath).ShouldBe(content);
    }

    [Fact]
    public void UseTranslationFile_TheWorkingCopysPatcherFiles_LeavesThemAlone()
    {
        // Arrange: the ledger and the snapshot describe the game file, not the source of the copy.
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        WriteFile(files.WorkingTranslationFilePath + ".ledger", "ledger");
        WriteFile(files.WorkingTranslationFilePath + ".iterations", "snapshot");

        // Act
        Result result = sut.UseTranslationFile(WritePlayersFile("polish.txt", "content"), files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.ReadAllText(files.WorkingTranslationFilePath + ".ledger").ShouldBe("ledger");
        File.ReadAllText(files.WorkingTranslationFilePath + ".iterations").ShouldBe("snapshot");
    }

    [Fact]
    public void UseTranslationFile_ForAnotherGameFile_LeavesTheFirstGameFilesStateAlone()
    {
        // Arrange: one install's ledger and stored hash must never judge or lose to another (finding 1).
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles first = sut.FilesFor(GameFile("LOTRO"));
        WriteFile(first.WorkingTranslationFilePath, "first copy");
        WriteFile(first.WorkingTranslationFilePath + ".ledger", "first ledger");
        WriteFile(first.GameVersionFilePath, "40.2|100|200|abc");
        DesktopPatchFiles second = sut.FilesFor(GameFile("LOTRO-copy"));

        // Act
        Result result = sut.UseTranslationFile(WritePlayersFile("polish.txt", "second copy"), second);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.ReadAllText(second.WorkingTranslationFilePath).ShouldBe("second copy");
        File.ReadAllText(first.WorkingTranslationFilePath).ShouldBe("first copy");
        File.ReadAllText(first.WorkingTranslationFilePath + ".ledger").ShouldBe("first ledger");
        File.ReadAllText(first.GameVersionFilePath).ShouldBe("40.2|100|200|abc");
    }

    [Theory]
    [InlineData("gone.txt")]
    [InlineData("unplugged-drive")]
    public void UseTranslationFile_AMissingFile_ReturnsNotFoundAndKeepsTheWorkingCopy(string missing)
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        WriteFile(files.WorkingTranslationFilePath, "earlier copy");
        string missingPath = missing.EndsWith(".txt", StringComparison.Ordinal)
            ? Path.Combine(PlayerFolder, missing)
            : Path.Combine(_root, missing, "polish.txt");

        // Act
        Result result = sut.UseTranslationFile(missingPath, files);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.DesktopPatchWorkspace.SourceNotFoundCode);
        result.Error.Message.ShouldContain(missingPath);
        File.ReadAllText(files.WorkingTranslationFilePath).ShouldBe("earlier copy");
        Directory.GetFiles(GameFolderOf(files)).ShouldBe([files.WorkingTranslationFilePath]);
    }

    [Fact]
    public void UseTranslationFile_AFolderInsteadOfAFile_ReturnsNotFoundAndWritesNothing()
    {
        // Arrange: a hand-edited config.json can name a folder; there is no file to read.
        DesktopPatchWorkspace sut = new(DataFolder);
        Directory.CreateDirectory(PlayerFolder);

        // Act
        Result result = sut.UseTranslationFile(PlayerFolder, sut.FilesFor(GameFile("LOTRO")));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.DesktopPatchWorkspace.SourceNotFoundCode);
        Directory.Exists(DataFolder).ShouldBeFalse();
    }

    [Fact]
    public void UseTranslationFile_ANetworkShareThatDoesNotAnswer_ReturnsNotFound()
    {
        // Arrange: on Windows a share that cannot be reached fails with its own error, not "file not found".
        DesktopPatchWorkspace sut = new(DataFolder);
        string onShare = $@"\\localhost\no-such-share-{Guid.NewGuid():N}\polish.txt";

        // Act
        Result result = sut.UseTranslationFile(onShare, sut.FilesFor(GameFile("LOTRO")));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.DesktopPatchWorkspace.SourceNotFoundCode);
    }

    [Fact]
    public void UseTranslationFile_AFileAnotherProgramHoldsOpenForWriting_IsStillCopied()
    {
        // Arrange: an editor may keep the file open while the player clicks „Graj”.
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        string playersFile = WritePlayersFile("polish.txt", "content");
        using FileStream editor = new(playersFile, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        // Act
        Result result = sut.UseTranslationFile(playersFile, files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.ReadAllText(files.WorkingTranslationFilePath).ShouldBe("content");
    }

    [Fact]
    public void UseTranslationFile_AFileAnotherProgramLocks_NamesTheFileAndKeepsTheWorkingCopy()
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        WriteFile(files.WorkingTranslationFilePath, "earlier copy");
        string playersFile = WritePlayersFile("polish.txt", "content");
        using FileStream locker = new(playersFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        Result result = sut.UseTranslationFile(playersFile, files);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.DesktopPatchWorkspace.SourceUnreadableCode);
        result.Error.Message.ShouldContain(playersFile);
        File.ReadAllText(files.WorkingTranslationFilePath).ShouldBe("earlier copy");
        Directory.GetFiles(GameFolderOf(files)).ShouldBe([files.WorkingTranslationFilePath]);
    }

    [Fact]
    public void UseTranslationFile_AReadOnlyFile_GivesAWorkingCopyTheNextRunCanReplace()
    {
        // Arrange: the player's file may carry the Read-only flag (a file from a CD, a hand-set flag).
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        string readOnlyFile = WritePlayersFile("polish.txt", "first");
        File.SetAttributes(readOnlyFile, FileAttributes.ReadOnly);
        string plainFile = WritePlayersFile("second.txt", "second");

        // Act
        Result first = sut.UseTranslationFile(readOnlyFile, files);
        bool readOnlyAfterFirst = File.GetAttributes(files.WorkingTranslationFilePath).HasFlag(FileAttributes.ReadOnly);
        Result second = sut.UseTranslationFile(plainFile, files);

        // Assert
        first.IsSuccess.ShouldBeTrue();
        readOnlyAfterFirst.ShouldBeFalse();
        second.IsSuccess.ShouldBeTrue();
        File.ReadAllText(files.WorkingTranslationFilePath).ShouldBe("second");
        File.GetAttributes(files.WorkingTranslationFilePath).HasFlag(FileAttributes.ReadOnly).ShouldBeFalse();
        Directory.GetFiles(GameFolderOf(files)).ShouldBe([files.WorkingTranslationFilePath]);
    }

    [Fact]
    public void UseTranslationFile_AWorkingCopyMarkedReadOnly_IsStillReplaced()
    {
        // Arrange
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        WriteFile(files.WorkingTranslationFilePath, "old copy");
        File.SetAttributes(files.WorkingTranslationFilePath, FileAttributes.ReadOnly);

        // Act
        Result result = sut.UseTranslationFile(WritePlayersFile("polish.txt", "new copy"), files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.ReadAllText(files.WorkingTranslationFilePath).ShouldBe("new copy");
    }

    [Fact]
    public void UseTranslationFile_TheWorkingCopyCannotBeReplaced_NamesTheWorkingCopyAndLeavesNoTempFile()
    {
        // Arrange: a folder where the working copy should be cannot be replaced by a file.
        DesktopPatchWorkspace sut = new(DataFolder);
        DesktopPatchFiles files = sut.FilesFor(GameFile("LOTRO"));
        Directory.CreateDirectory(files.WorkingTranslationFilePath);

        // Act
        Result result = sut.UseTranslationFile(WritePlayersFile("polish.txt", "content"), files);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.DesktopPatchWorkspace.FileSystemErrorCode);
        result.Error.Message.ShouldContain(files.WorkingTranslationFilePath);
        Directory.GetFiles(GameFolderOf(files)).ShouldBeEmpty();
    }

    [Fact]
    public void UseTranslationFile_TheDataFolderCannotBeCreated_ReturnsAFileSystemErrorThatNamesTheDataFolder()
    {
        // Arrange: a file where the data folder should be.
        DesktopPatchWorkspace sut = new(DataFolder);
        string playersFile = WritePlayersFile("polish.txt", "content");
        File.WriteAllText(DataFolder, "not a folder");

        // Act
        Result result = sut.UseTranslationFile(playersFile, sut.FilesFor(GameFile("LOTRO")));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.DesktopPatchWorkspace.FileSystemErrorCode);
        result.Error.Message.ShouldContain(Path.GetFullPath(DataFolder));
    }

    private static string GameFolderOf(DesktopPatchFiles files) => Path.GetDirectoryName(files.WorkingTranslationFilePath)!;

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string WritePlayersFile(string name, string content)
    {
        Directory.CreateDirectory(PlayerFolder);
        string path = Path.Combine(PlayerFolder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private string GameFile(string folder) => Path.Combine(_root, folder, "client_local_English.dat");
}

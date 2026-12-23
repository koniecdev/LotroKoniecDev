using System.Security.AccessControl;
using System.Security.Principal;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// How a save of the downloaded translation file replaces the old one, and what it does while another program holds
/// one of the files (#1381, #1383). Only Windows refuses to replace a file in use, so these cases live here.
/// </summary>
public sealed class TranslationFileCacheTests : IDisposable
{
    private static readonly FileSystemAccessRule NobodyWrites = new(
        WindowsIdentity.GetCurrent().User!, FileSystemRights.WriteData,
        InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly, AccessControlType.Deny);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-translation-file-held-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Save_WithNoOtherProgramInTheWay_ShouldReplaceBothFilesWithoutAWriteInPlace()
    {
        // Arrange: the rule lets a new file be filled while it is made, and refuses every later open for writing.
        TranslationFileCache sut = new();
        string path = Path.Combine(_folder, "polish.txt");
        sut.Save(path, "earlier", "\"earlier\"").IsSuccess.ShouldBeTrue();
        DirectoryInfo folder = new(_folder);
        DirectorySecurity security = folder.GetAccessControl();
        security.AddAccessRule(NobodyWrites);
        folder.SetAccessControl(security);

        // Act
        Result save = sut.Save(path, "new", "\"new\"");

        // Assert: a close in the middle of a write in place would leave half a file.
        save.IsSuccess.ShouldBeTrue();
        File.ReadAllText(path).ShouldBe("new");
        sut.ReadETag(path).ShouldBe("\"new\"");
    }

    [Theory]
    [InlineData(FileShare.ReadWrite)]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)]
    public void Save_WhileAnotherProgramReadsTheFileAndAllowsWrites_ShouldStillSaveTheNewFile(FileShare share)
    {
        // Arrange: Windows refuses the move here, also when the other program allows a delete.
        TranslationFileCache sut = new();
        string path = Path.Combine(_folder, "polish.txt");
        sut.Save(path, "earlier", "\"earlier\"").IsSuccess.ShouldBeTrue();
        Result save;

        // Act
        using (new FileStream(path, FileMode.Open, FileAccess.Read, share))
        {
            save = sut.Save(path, "new", "\"new\"");
        }

        // Assert
        save.IsSuccess.ShouldBeTrue();
        File.ReadAllText(path).ShouldBe("new");
        sut.ReadETag(path).ShouldBe("\"new\"");
        Directory.GetFiles(_folder).Select(Path.GetFileName).ShouldBe(["polish.txt", "polish.txt.etag"], ignoreOrder: true);
    }

    [Fact]
    public void Save_WhileAnotherProgramReadsTheTemporaryFile_ShouldStillSaveTheNewFile()
    {
        // Arrange: a virus scanner opens the file that was just written, so Windows refuses to move it.
        TranslationFileCache sut = new();
        string path = Path.Combine(_folder, "polish.txt");
        sut.Save(path, "earlier", "\"earlier\"").IsSuccess.ShouldBeTrue();
        Result save;

        // Act
        using (new FileStream(path + ".tmp", FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite))
        {
            save = sut.Save(path, "new", "\"new\"");
        }

        // Assert
        save.IsSuccess.ShouldBeTrue();
        File.ReadAllText(path).ShouldBe("new");
        sut.ReadETag(path).ShouldBe("\"new\"");
    }

    [Fact]
    public void Save_WhileAnotherProgramAllowsNoWrites_ShouldFailAndKeepTheEarlierFileWithItsETag()
    {
        // Arrange
        TranslationFileCache sut = new();
        string path = Path.Combine(_folder, "polish.txt");
        sut.Save(path, "earlier", "\"earlier\"").IsSuccess.ShouldBeTrue();
        Result save;

        // Act
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            save = sut.Save(path, "new", "\"new\"");
        }

        // Assert
        save.IsFailure.ShouldBeTrue();
        File.ReadAllText(path).ShouldBe("earlier");
        sut.ReadETag(path).ShouldBe("\"earlier\"");
        Directory.GetFiles(_folder).Select(Path.GetFileName).ShouldBe(["polish.txt", "polish.txt.etag"], ignoreOrder: true);
    }
}

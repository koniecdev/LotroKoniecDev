using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The save of a downloaded translation file while another program, such as an editor, has the old one open
/// (#1381, #1383). Only Windows refuses to replace a file in use, so this case lives here.
/// </summary>
public sealed class TranslationFileCacheTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-translation-file-held-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(FileShare.ReadWrite)]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)]
    public void Save_WhileAnotherProgramReadsTheFile_ShouldFailAndKeepTheEarlierFileWithItsETag(FileShare share)
    {
        // Arrange: Windows refuses the move also when the other program allows a delete.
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
        save.IsFailure.ShouldBeTrue();
        File.ReadAllText(path).ShouldBe("earlier");
        sut.ReadETag(path).ShouldBe("\"earlier\"");
        Directory.GetFiles(_folder).Select(Path.GetFileName).ShouldBe(["polish.txt", "polish.txt.etag"], ignoreOrder: true);
    }
}

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The cases of the clean start's files that need Windows file semantics (spec 0022): a game file another
/// program holds open. The other cases run on any OS in <c>Infrastructure.Tests.Integration</c>.
/// </summary>
public sealed class CleanStartFilesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lotro-clean-start-tests-{Guid.NewGuid():N}");

    private readonly CleanStartFiles _sut = new();

    private string DatFilePath => Path.Combine(_directory, DatFileConstants.DatFileName);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Inspect_AGameFileAWriterHolds_SaysItIsInUse()
    {
        // Arrange: the launcher writing the new file, as far as Windows shows it.
        WriteGameFile();
        using FileStream writer = new(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.IsGameFileInUse.ShouldBeTrue();
    }

    [Fact]
    public void Inspect_AGameFileAReaderHolds_SaysItIsFree()
    {
        // Arrange
        WriteGameFile();
        using FileStream reader = new(DatFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.IsGameFileInUse.ShouldBeFalse();
    }

    [Fact]
    public void SetAside_AGameFileAnotherProgramHolds_FailsAndLeavesItWhereItIs()
    {
        // Arrange
        WriteGameFile();
        using FileStream holder = new(DatFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Act
        Result result = _sut.SetAside(DatFilePath);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        File.Exists(DatFilePath).ShouldBeTrue();
        File.Exists(Path.Combine(_directory, DatFileConstants.SetAsideDatFileName)).ShouldBeFalse();
    }

    private void WriteGameFile()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(DatFilePath, "game");
    }
}

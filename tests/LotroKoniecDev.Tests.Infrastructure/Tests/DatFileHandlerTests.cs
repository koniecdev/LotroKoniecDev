using System.Buffers.Binary;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Diagnostics;
using LotroKoniecDev.Infrastructure.Windows.DatFile;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The rule of the mark that a stopped write leaves in the header of a DAT (ADR-0085), on small stand-in files that
/// <c>datexport.dll</c> refuses to open. What the library does with a real DAT is in <c>Tests.E2E</c>.
/// </summary>
public sealed class DatFileHandlerTests : IDisposable
{
    private const uint DatHeaderMagic = 0x5442;

    private const int DatHeaderMagicOffset = 0x140;

    private const int StoppedWriteMarkOffset = 0x16C;

    private const int FileLength = 4096;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lotro-dat-handler-tests-{Guid.NewGuid():N}");

    private readonly DatFileHandler _sut = new(new WriteAccessChecker());

    private string DatFilePath => Path.Combine(_directory, "client_local_English.dat");

    public void Dispose()
    {
        _sut.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void FinishStoppedWrite_AFileWithNoMark_ShouldSucceedAndChangeNothing()
    {
        // Arrange: the library refuses this file, so success shows that nobody asked the library.
        byte[] content = WriteDatFile(stoppedWriteMark: 0);

        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.ReadAllBytes(DatFilePath).ShouldBe(content);
        Directory.GetFiles(_directory).ShouldBe([DatFilePath]);
    }

    [Fact]
    public void FinishStoppedWrite_NoFile_ShouldSucceed()
    {
        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData("C:\\game\0\\client_local_English.dat")]
    [InlineData("C:\\ga?me\\client_local_English.dat")]
    public void FinishStoppedWrite_APathWindowsCannotRead_ShouldSucceed(string datFilePath)
    {
        // Act: the path comes from config.json, and every „Graj” asks this first.
        Result result = _sut.FinishStoppedWrite(datFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void FinishStoppedWrite_AHeaderAnotherProgramHolds_ShouldSucceed()
    {
        // Arrange: the launcher in the middle of its own save. The open that follows then says that the file is in use.
        WriteDatFile(stoppedWriteMark: 1);
        using FileStream holder = new(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void FinishStoppedWrite_AMarkedFileTheLibraryCannotOpen_ShouldFail()
    {
        // Arrange: the journal that would finish the file is missing.
        WriteDatFile(stoppedWriteMark: 1);

        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.StoppedWriteNotFinished(DatFilePath));
    }

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_AMarkedFileThatCannotBeFinished_ShouldRefuseIt(DatFileAccess access)
    {
        // Arrange
        WriteDatFile(stoppedWriteMark: 1);

        // Act
        Result<int> result = _sut.Open(DatFilePath, access);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.StoppedWriteNotFinished(DatFilePath));
    }

    /// <summary>The patch asks the file for the reason only when it gets exactly this error (#1248).</summary>
    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_AFileWithNoMarkThatTheLibraryRefuses_ShouldReturnThePlainError(DatFileAccess access)
    {
        // Arrange
        WriteDatFile(stoppedWriteMark: 0);

        // Act
        Result<int> result = _sut.Open(DatFilePath, access);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.CannotOpen(DatFilePath));
    }

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_AMarkedFileAnotherProgramHolds_ShouldReturnThePlainError(DatFileAccess access)
    {
        // Arrange
        WriteDatFile(stoppedWriteMark: 1);
        using FileStream holder = new(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        Result<int> result = _sut.Open(DatFilePath, access);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.CannotOpen(DatFilePath));
    }

    private byte[] WriteDatFile(uint stoppedWriteMark)
    {
        byte[] content = new byte[FileLength];
        BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(DatHeaderMagicOffset), DatHeaderMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(StoppedWriteMarkOffset), stoppedWriteMark);

        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(DatFilePath, content);

        return content;
    }
}

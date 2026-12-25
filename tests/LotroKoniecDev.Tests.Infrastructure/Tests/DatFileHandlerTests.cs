using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Application.Features.Patching;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Infrastructure.Diagnostics;
using LotroKoniecDev.Infrastructure.Windows.DatFile;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Infrastructure.Shared;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The rule of the mark that a stopped write leaves in the header of a DAT (ADR-0085), on small stand-in files that
/// <c>datexport.dll</c> refuses to open, and the answers of the real library on a small DAT that it makes itself.
/// What the library does with the game's own DAT is in <c>Tests.E2E</c>, except for the font step (ADR-0083): the CLI
/// has no command that shows a font number, so the step runs here, over the small DAT and over a copy of the game's own.
/// </summary>
public sealed class DatFileHandlerTests : IDisposable
{
    private const uint DatHeaderMagic = 0x5442;

    private const int DatHeaderMagicOffset = 0x140;

    private const int StoppedWriteMarkOffset = 0x16C;

    private const int FileLength = 4096;

    private const int TextFileId = 0x25000001;

    private const int SharedStylesFileId = 0x22000002;

    private const int DeedLogFileId = 0x22000045;

    private const int DefaultFontFileId = 0x58000000;

    private const int Verdana14FileId = 0x42000001;

    private const int Verdana16FileId = 0x42000018;

    private const int Version = 3;

    private const int Iteration = 26739;

    /// <summary>The length of one of the library's own records in an empty DAT. Every open reads that record.</summary>
    private const int LibraryRecordLengthOffset = 0x628;

    /// <summary>The length of the first entry of a journal. The new file length stands before it.</summary>
    private const int JournalFirstLengthOffset = 8;

    /// <summary>More than the small DAT has room for, so the file has to grow.</summary>
    private const int LargeSize = 4 * 1024 * 1024;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lotro-dat-handler-tests-{Guid.NewGuid():N}");

    private readonly DatFileHandler _sut = new(new WriteAccessChecker());

    private string DatFilePath => Path.Combine(_directory, "client_local_English.dat");

    private string JournalPath => DatFilePath + ".jrnl";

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
    public void FinishStoppedWrite_AFolderInPlaceOfTheFile_ShouldSucceed()
    {
        // Arrange: Windows answers a read of a folder with "access denied", as for a file the player may not read.
        Directory.CreateDirectory(DatFilePath);

        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void FinishStoppedWrite_ABlankPath_ShouldThrow(string? datFilePath)
    {
        // Act
        Action action = () => _sut.FinishStoppedWrite(datFilePath!);

        // Assert
        action.ShouldThrow<ArgumentException>();
    }

    [Fact]
    public void FinishStoppedWrite_AfterDispose_ShouldThrow()
    {
        // Arrange
        _sut.Dispose();

        // Act
        Action action = () => _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        action.ShouldThrow<ObjectDisposedException>();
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

    [Fact]
    public void FinishStoppedWrite_AMarkedFileAndNoLibrary_ShouldSayThatTheLibraryIsMissing()
    {
        // Arrange
        WriteDatFile(stoppedWriteMark: 1);
        using SecondDatFileHandler second = new() { LoadFailure = new DllNotFoundException() };

        // Act
        Result result = second.Handler.FinishStoppedWrite(DatFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Message.ShouldContain("datexport.dll not found");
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

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_AHeaderThatCannotBeRead_ShouldNotAskTheLibrary(DatFileAccess access)
    {
        // Arrange: the other program can let go of a half-changed file a moment later, and the library would open it.
        // A library that is asked here says that it is missing.
        WriteDatFile(stoppedWriteMark: 1);
        using FileStream holder = new(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using SecondDatFileHandler second = new() { LoadFailure = new DllNotFoundException() };

        // Act
        Result<int> result = second.Handler.Open(DatFilePath, access);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.CannotOpen(DatFilePath));
    }

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_NoLibrary_ShouldSayThatTheLibraryIsMissing(DatFileAccess access)
    {
        // Arrange: an antivirus program can take the library away.
        WriteDatFile(stoppedWriteMark: 0);
        using SecondDatFileHandler second = new() { LoadFailure = new DllNotFoundException() };

        // Act
        Result<int> result = second.Handler.Open(DatFilePath, access);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Message.ShouldContain("datexport.dll not found");
    }

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_TheLibraryThrows_ShouldLetGoOfTheFile(DatFileAccess access)
    {
        // Arrange
        CreateDatThatMakesTheLibraryThrow();

        // Act
        Result<int> result = _sut.Open(DatFilePath, access);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldNotBe(
            DomainErrors.DatFile.CannotOpen(DatFilePath), "precondition: the library must throw, not only refuse the file");
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
    }

    [Fact]
    public void ReadVersion_TheLibraryThrows_ShouldLetGoOfTheFile()
    {
        // Arrange
        CreateDatThatMakesTheLibraryThrow();

        // Act
        Result<DatVersionInfo> result = _sut.ReadVersion(DatFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldNotBe(
            DomainErrors.DatFile.CannotOpen(DatFilePath), "precondition: the library must throw, not only refuse the file");
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
    }

    [Fact]
    public void ReadVersion_NoLibrary_ShouldSayThatTheLibraryIsMissing()
    {
        // Arrange
        WriteDatFile(stoppedWriteMark: 0);
        using SecondDatFileHandler second = new() { LoadFailure = new DllNotFoundException() };

        // Act
        Result<DatVersionInfo> result = second.VersionReader.ReadVersion(DatFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Message.ShouldContain("datexport.dll not found");
    }

    [Fact]
    public void ReadVersion_ADatTheLibraryOpens_ShouldReturnItsNumbers()
    {
        // Arrange
        CreateSmallDat();

        // Act
        Result<DatVersionInfo> result = _sut.ReadVersion(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new DatVersionInfo(VnumDatFile: 112, VnumGameData: 3));
    }

    [Fact]
    public void ReadVersion_AFileTheLibraryRefuses_ShouldFail()
    {
        // Arrange
        WriteDatFile(stoppedWriteMark: 0);

        // Act
        Result<DatVersionInfo> result = _sut.ReadVersion(DatFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.DatFile.CannotOpen(DatFilePath));
    }

    [Fact]
    public void GetSubfileData_ASubfileThatIsThere_ShouldReturnItsBytes()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Act
        Result<byte[]> result = _sut.GetSubfileData(handle, TextFileId, 3);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe([1, 2, 3]);
    }

    [Theory]
    [InlineData(0x25000002, 3)]
    [InlineData(TextFileId, 4)]
    public void GetSubfileData_TheLibraryReadsAnotherNumberOfBytes_ShouldFail(int fileId, int size)
    {
        // Arrange: a missing subfile, and a size the subfile does not have. The bytes would be leftovers of our own
        // memory, and a put back would write them into the game.
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Act
        Result<byte[]> result = _sut.GetSubfileData(handle, fileId, size);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("DatFile.ReadError");
    }

    [Fact]
    public void PutSubfileData_ASubfileThatIsThere_ShouldReplaceIt()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Act
        Result result = _sut.PutSubfileData(handle, TextFileId, [4, 5, 6, 7], Version, Iteration);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        SaveAndListSubfiles(handle).ShouldContainKeyAndValue(TextFileId, (4, Iteration));
    }

    [Fact]
    public void PutSubfileData_ASubfileThatIsNotThere_ShouldRefuseAndAddNothing()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);

        // Act
        Result result = _sut.PutSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.DeleteRefused(TextFileId));
        SaveAndListSubfiles(handle).ShouldNotContainKey(TextFileId);
    }

    [Fact]
    public void PutSubfileData_EmptyData_ShouldFailAndKeepTheSubfile()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Act
        Result result = _sut.PutSubfileData(handle, TextFileId, [], Version, Iteration);

        // Assert
        result.IsFailure.ShouldBeTrue();
        SaveAndListSubfiles(handle).ShouldContainKeyAndValue(TextFileId, (3, Iteration));
    }

    [Fact]
    public void PutSubfileData_NoData_ShouldThrow()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);

        // Act
        Action action = () => _sut.PutSubfileData(handle, TextFileId, null!, Version, Iteration);

        // Assert
        action.ShouldThrow<ArgumentNullException>();
    }

    [Fact]
    public void PutSubfileData_AHandleItDidNotOpen_ShouldThrow()
    {
        // Arrange: the library keeps one list of handles for the whole process, and a handle that is not on it ends
        // the process.
        CreateSmallDat();
        using DatFileHandler other = new(new WriteAccessChecker());
        int handle = other.Open(DatFilePath, DatFileAccess.ReadWrite).Value;

        // Act
        Action action = () => _sut.PutSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Assert
        action.ShouldThrow<ArgumentException>();
    }

    [Fact]
    public void PutSubfileData_AfterDispose_ShouldThrow()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.Dispose();

        // Act
        Action action = () => _sut.PutSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Assert
        action.ShouldThrow<ObjectDisposedException>();
    }

    [Fact]
    public void PutSubfileData_TheLibraryThrows_ShouldReturnAWriteError()
    {
        // Arrange
        CreateSmallDat();
        using SecondDatFileHandler second = new();
        int handle = second.Handler.Open(DatFilePath, DatFileAccess.ReadWrite).Value;
        second.LoadFailure = new DllNotFoundException("broken");

        // Act
        Result result = second.Handler.PutSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.WriteError(TextFileId, "broken"));
    }

    [Fact]
    public void PutSubfileData_NoMemory_ShouldNameTheSize()
    {
        // Arrange
        CreateSmallDat();
        using SecondDatFileHandler second = new();
        int handle = second.Handler.Open(DatFilePath, DatFileAccess.ReadWrite).Value;
        second.LoadFailure = new OutOfMemoryException();

        // Act
        Result result = second.Handler.PutSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.WriteError(TextFileId, "Out of memory allocating 3 bytes"));
    }

    [Fact]
    public void PutBackSubfileData_ASubfileThatIsGone_ShouldWriteIt()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);

        // Act
        Result result = _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        SaveAndListSubfiles(handle).ShouldContainKeyAndValue(TextFileId, (3, Iteration));
    }

    [Fact]
    public void PutBackSubfileData_TheLibraryRefusesTheWrite_ShouldFail()
    {
        // Arrange: the library answers -1, as it does on a full disk.
        int handle = OpenSmallDat(DatFileAccess.Read);

        // Act
        Result result = _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("DatFile.WriteError");
    }

    [Fact]
    public void Flush_TheJournalCannotBeWritten_ShouldFail()
    {
        // Arrange
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);
        using FileStream holder = new(JournalPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        // Act
        Result result = _sut.Flush(handle);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.DatFile.SaveFailed);
    }

    [Fact]
    public void Flush_TheGameFileCannotGrow_ShouldFail()
    {
        // Arrange: the library answers the first call with success here. Only the second call fails (ADR-0085 §4).
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, new byte[LargeSize], Version, Iteration);
        using FullDisk fullDisk = new();

        // Act
        Result result = _sut.Flush(handle);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.DatFile.SaveFailed);
    }

    [Fact]
    public void Flush_AFolderThatRefusesNewFiles_ShouldSaveWithNoJournal()
    {
        // Arrange: the journal cannot be made, as in the folder of a player who allowed only the text file (spec 0016).
        IWriteAccessChecker refusingFolder = Substitute.For<IWriteAccessChecker>();
        refusingFolder.RefusesNewFiles(_directory).Returns(true);
        using DatFileHandler sut = new(refusingFolder);
        CreateSmallDat();
        int handle = sut.Open(DatFilePath, DatFileAccess.ReadWrite).Value;
        sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);
        using FileStream holder = new(JournalPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        // Act
        Result result = sut.Flush(handle);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Close_AfterASaveWhoseJournalCannotBeWritten_ShouldLetGoOfTheFile()
    {
        // Arrange: „Graj” starts the game also after a failed save, and our window stays open next to it. A file we
        // still hold is a file the launcher cannot open.
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);
        using FileStream holder = new(JournalPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Result flushResult = _sut.Flush(handle);

        // Act
        _sut.Close(handle);

        // Assert
        flushResult.IsFailure.ShouldBeTrue("precondition: the save must fail, or this proves nothing");
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
    }

    [Fact]
    public void Close_AfterAFailedSave_ShouldKeepTheOtherFilesOfTheProcessOpen()
    {
        // Arrange: the app's log is such a file.
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        using FileStream log = new(
            Path.Combine(_directory, "app.log"), FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);
        using FileStream holder = new(JournalPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Result flushResult = _sut.Flush(handle);

        // Act
        _sut.Close(handle);

        // Assert
        flushResult.IsFailure.ShouldBeTrue("precondition: the save must fail, or this proves nothing");
        Should.NotThrow(() => log.Write([1, 2, 3]));
    }

    [Fact]
    public void Close_OfAFileThatIsNotLocked_ShouldKeepOurOtherHandleToIt()
    {
        // Arrange
        CreateSmallDat();
        using FileStream ours = new(
            DatFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        int handle = _sut.Open(DatFilePath, DatFileAccess.Read).Value;

        // Act
        _sut.Close(handle);

        // Assert
        Should.NotThrow(() => ours.ReadByte());
    }

    [Fact]
    public void Close_AfterASaveThatStoppedHalfWay_ShouldLetGoOfTheFile()
    {
        // Act
        SaveOnAFullDisk();

        // Assert
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
    }

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_ASaveThatStoppedHalfWay_ShouldFinishItFirst(DatFileAccess access)
    {
        // Arrange
        SaveOnAFullDisk();

        // Act
        Result<int> result = _sut.Open(DatFilePath, access);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _sut.GetAllSubfileSizes(result.Value).ShouldContainKeyAndValue(TextFileId, (LargeSize, Iteration));
        File.Exists(JournalPath).ShouldBeFalse();
    }

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_ASaveThatStoppedHalfWayInAFolderThatRefusesNewFiles_ShouldFinishItFirst(DatFileAccess access)
    {
        // Arrange: the journal is there, but nobody may write or delete it, as in the folder of a player who allowed
        // only the text file (spec 0016). The library then cannot save its own small batch when it closes the file.
        SaveOnAFullDisk();
        IWriteAccessChecker refusingFolder = Substitute.For<IWriteAccessChecker>();
        refusingFolder.RefusesNewFiles(_directory).Returns(true);
        using DatFileHandler sut = new(refusingFolder);
        using FileStream journal = new(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Act
        Result<int> result = sut.Open(DatFilePath, access);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        sut.GetAllSubfileSizes(result.Value).ShouldContainKeyAndValue(TextFileId, (LargeSize, Iteration));
    }

    [Fact]
    public void FinishStoppedWrite_TheLibraryThrows_ShouldLetGoOfTheFileAndFinishItLater()
    {
        // Arrange: the library asks for as much memory as the journal says, and gives up with an exception.
        SaveOnAFullDisk();
        byte[] goodJournal = File.ReadAllBytes(JournalPath);
        byte[] forgedJournal = [.. goodJournal];
        BinaryPrimitives.WriteUInt32LittleEndian(forgedJournal.AsSpan(JournalFirstLengthOffset), 0xFFFB_FFFF);
        File.WriteAllBytes(JournalPath, forgedJournal);

        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
        File.WriteAllBytes(JournalPath, goodJournal);
        _sut.FinishStoppedWrite(DatFilePath).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void FinishStoppedWrite_AHeaderThatCannotBeReadAfterIt_ShouldFail()
    {
        // Arrange: the library finishes the save, but Windows refuses our look at the mark after it. Then nobody knows
        // that the file is whole.
        SaveOnAFullDisk();
        using FullDisk disk = new(changesBeforeFull: int.MaxValue, beforeChange: DenyReading);

        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        File.Exists(JournalPath).ShouldBeFalse("precondition: the library must finish the save, or this proves nothing");
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.DatFile.StoppedWriteNotFinished(DatFilePath));
    }

    [Fact]
    public void FinishStoppedWrite_TheDiskIsStillFull_ShouldFailAndLetGoOfTheFile()
    {
        // Arrange
        SaveOnAFullDisk();
        using FullDisk fullDisk = new();

        // Act
        Result result = _sut.FinishStoppedWrite(DatFilePath);

        // Assert
        result.Error.ShouldBe(DomainErrors.DatFile.StoppedWriteNotFinished(DatFilePath));
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
    }

    [Theory]
    [InlineData(DatFileAccess.Read)]
    [InlineData(DatFileAccess.ReadWrite)]
    public void Open_TheDiskIsFullAgainRightAfterTheSaveIsFinished_ShouldRefuseTheFile(DatFileAccess access)
    {
        // Arrange: the library finishes the save, then writes a small batch of its own when it closes the file. That
        // batch sets the mark too, and here it stops half way.
        SaveOnAFullDisk();
        using FullDisk fullDisk = new(changesBeforeFull: 1);

        // Act
        Result<int> result = _sut.Open(DatFilePath, access);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(DomainErrors.DatFile.StoppedWriteNotFinished(DatFilePath));
    }

    [Fact]
    public void Open_AfterASaveOnADiskTooFullForANewFile_ShouldFinishIt()
    {
        // Arrange: the folder check could make no file, but no rights are missing. A write with no journal would break
        // the game file now (ADR-0085 §6).
        IWriteAccessChecker fullFolder = Substitute.For<IWriteAccessChecker>();
        fullFolder.CanWriteTo(_directory).Returns(false);
        fullFolder.RefusesNewFiles(_directory).Returns(false);
        using DatFileHandler sut = new(fullFolder);
        CreateSmallDat();
        int handle = sut.Open(DatFilePath, DatFileAccess.ReadWrite).Value;
        using (new FullDisk())
        {
            sut.PutBackSubfileData(handle, TextFileId, new byte[LargeSize], Version, Iteration);
            sut.Flush(handle);
            sut.Close(handle);
        }

        // Act
        Result<int> result = sut.Open(DatFilePath, DatFileAccess.Read);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        sut.GetAllSubfileSizes(result.Value).ShouldContainKeyAndValue(TextFileId, (LargeSize, Iteration));
    }

    [Fact]
    public void Close_AHandleItDidNotOpen_ShouldNotCloseTheFile()
    {
        // Arrange: the library keeps one list of handles for the whole process.
        CreateSmallDat();
        using DatFileHandler other = new(new WriteAccessChecker());
        int handle = other.Open(DatFilePath, DatFileAccess.ReadWrite).Value;

        // Act
        _sut.Close(handle);

        // Assert
        Should.Throw<IOException>(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
    }

    [Fact]
    public void Close_TheLibraryThrows_ShouldNotThrowAndLetGoOfTheFile()
    {
        // Arrange
        CreateSmallDat();
        using SecondDatFileHandler second = new();
        int handle = second.Handler.Open(DatFilePath, DatFileAccess.ReadWrite).Value;
        second.LoadFailure = new DllNotFoundException();

        // Act
        Exception? exception = Record.Exception(() => second.Handler.Close(handle));

        // Assert
        exception.ShouldBeNull();
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
    }

    [Fact]
    public void Close_OfAFileWeMayNoLongerRead_ShouldKeepOurOtherHandleToIt()
    {
        // Arrange: Windows says "access denied" here, which is not a lock.
        CreateSmallDat();
        using FileStream ours = new(
            DatFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        int handle = _sut.Open(DatFilePath, DatFileAccess.Read).Value;
        DenyReading();

        // Act
        _sut.Close(handle);

        // Assert
        Should.Throw<UnauthorizedAccessException>(() => File.OpenRead(DatFilePath).Dispose());
        Should.NotThrow(() => ours.ReadByte());
    }

    [Fact]
    public async Task Close_AfterAFailedSaveWhileAThreadWaitsForAPipe_ShouldNotWaitForIt()
    {
        // Arrange: Windows answers a question about such a pipe only after the read ends.
        using AnonymousPipeServerStream pipe = new(PipeDirection.In);
        using AnonymousPipeClientStream writer = new(PipeDirection.Out, pipe.ClientSafePipeHandle);
        Task<int> reading = Task.Factory.StartNew(pipe.ReadByte, TaskCreationOptions.LongRunning);
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, [1, 2, 3], Version, Iteration);
        using FileStream holder = new(JournalPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Result flushResult = _sut.Flush(handle);

        // Act
        Task closing = Task.Run(() => _sut.Close(handle));
        bool isClosedFirst = await Task.WhenAny(closing, Task.Delay(TimeSpan.FromSeconds(10))) == closing;
        bool isStillReading = !reading.IsCompleted;
        writer.WriteByte(1);
        await reading;
        await closing;

        // Assert
        flushResult.IsFailure.ShouldBeTrue("precondition: the save must fail, or this proves nothing");
        isStillReading.ShouldBeTrue("precondition: the read must still wait, or this proves nothing");
        isClosedFirst.ShouldBeTrue();
    }

    [Fact]
    public void ReplaceFonts_ASmallDat_ShouldChangeOnlyTheFontNumbersAndLetGoOfTheFile()
    {
        // Arrange
        CreateSmallDatWithFontsWithoutPolishLetters();
        using CapturingLoggerFactory loggerFactory = new();
        GameFontService step = new(_sut, loggerFactory.CreateLogger<GameFontService>());

        // Act
        bool isGameFileDamaged = step.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        loggerFactory.Entries.ShouldAllBe(entry => entry.Level == LogLevel.Information);
        Should.NotThrow(() => File.Open(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());

        int handle = _sut.Open(DatFilePath, DatFileAccess.Read).Value;
        Dictionary<int, (int Size, int Iteration)> records = _sut.GetAllSubfileSizes(handle);
        records.ShouldContainKeyAndValue(SharedStylesFileId, (9, Iteration));
        records.ShouldContainKeyAndValue(DefaultFontFileId, (6, Iteration));
        _sut.GetSubfileVersion(handle, SharedStylesFileId).ShouldBe(Version);
        _sut.GetSubfileData(handle, SharedStylesFileId, 9).Value.ShouldBe([1, 0xE9, 6, 0, 0, 0x18, 0, 0, 0x42]);
        _sut.GetSubfileData(handle, DeedLogFileId, 9).Value.ShouldBe([1, 0xE9, 6, 0, 0, 0x01, 0, 0, 0x42]);
        _sut.GetSubfileData(handle, DefaultFontFileId, 6).Value.ShouldBe([1, 0x01, 0, 0, 0x42, 2]);
    }

    [Fact]
    public void ReplaceFonts_ASecondRunOverASmallDat_ShouldWriteNothing()
    {
        // Arrange: an open for writing changes the time of the file, also when nothing is written after it.
        CreateSmallDatWithFontsWithoutPolishLetters();
        using CapturingLoggerFactory loggerFactory = new();
        GameFontService step = new(_sut, loggerFactory.CreateLogger<GameFontService>());
        step.ReplaceFonts(DatFilePath);
        DateTime earlier = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(DatFilePath, earlier);

        // Act
        step.ReplaceFonts(DatFilePath);

        // Assert
        File.GetLastWriteTimeUtc(DatFilePath).ShouldBe(earlier);
    }

    /// <summary>
    /// Needs the game file of the E2E suite and skips without it. The copy has about 2 GB, in a folder whose name the
    /// E2E suite cleans up when a run of this test was killed.
    /// </summary>
    [SkippableFact]
    public void ReplaceFonts_ACopyOfTheGameFile_ShouldLeaveNoFontWithoutPolishLetters()
    {
        // Arrange
        string gameFilePath = Path.Combine(
            RepositoryFolder.Find(), "tests", "LotroKoniecDev.Tests.E2E", "TestData", "client_local_English.dat");
        Skip.IfNot(File.Exists(gameFilePath), $"This test needs the game file {gameFilePath}.");
        string folder = Path.Combine(Path.GetTempPath(), $"lotro_e2e_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(folder);
            string copyPath = Path.Combine(folder, "client_local_English.dat");
            File.Copy(gameFilePath, copyPath);
            PutAnOldFontNumberBack(copyPath);
            using CapturingLoggerFactory loggerFactory = new();
            GameFontService step = new(_sut, loggerFactory.CreateLogger<GameFontService>());
            Dictionary<int, (int Size, int Iteration, int Version)> recordsBefore = ListRecords(copyPath);
            Dictionary<int, byte[]> fontRecordsBefore = ReadFontRecords(copyPath);

            // Act
            bool isGameFileDamaged = step.ReplaceFonts(copyPath);
            DateTime writtenByTheFirstRun = File.GetLastWriteTimeUtc(copyPath);
            step.ReplaceFonts(copyPath);
            DateTime writtenByTheSecondRun = File.GetLastWriteTimeUtc(copyPath);

            // Assert
            Dictionary<int, (int Size, int Iteration, int Version)> recordsAfter = ListRecords(copyPath);
            Dictionary<int, byte[]> fontRecordsAfter = ReadFontRecords(copyPath);
            FontRecordsToChange(fontRecordsBefore)
                .ShouldContain(SharedStylesFileId, "precondition: a font without Polish letters must be there, or this proves nothing");
            isGameFileDamaged.ShouldBeFalse();
            loggerFactory.Entries.ShouldAllBe(entry => entry.Level == LogLevel.Information);
            FontRecordsToChange(fontRecordsAfter).ShouldBeEmpty();
            fontRecordsBefore.Keys
                .Where(fileId => !fontRecordsAfter[fileId].AsSpan().SequenceEqual(
                    GameFontRule.Replace(fileId, fontRecordsBefore[fileId], _ => true).NewData ?? fontRecordsBefore[fileId]))
                .ShouldBeEmpty();
            recordsAfter.Count.ShouldBe(recordsBefore.Count);
            recordsAfter.Except(recordsBefore).ShouldBeEmpty();
            writtenByTheSecondRun.ShouldBe(writtenByTheFirstRun);
        }
        finally
        {
            // A helper that threw left the copy open, and the delete would then hide its exception.
            _sut.Dispose();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Constructor_NoWriteAccessChecker_ShouldThrow()
    {
        // Act
        Action action = () => _ = new DatFileHandler(null!);

        // Assert
        action.ShouldThrow<ArgumentNullException>();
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

    /// <summary>The library asks for as much memory as one of its records says, and gives up with an exception.</summary>
    private void CreateDatThatMakesTheLibraryThrow()
    {
        CreateSmallDat();
        byte[] content = File.ReadAllBytes(DatFilePath);
        BinaryPrimitives.WriteUInt32LittleEndian(content.AsSpan(LibraryRecordLengthOffset), 0xFFFB_FFFF);
        File.WriteAllBytes(DatFilePath, content);
    }

    private void CreateSmallDat()
    {
        Directory.CreateDirectory(_directory);
        SmallDat.Create(DatFilePath);
    }

    private int OpenSmallDat(DatFileAccess access)
    {
        CreateSmallDat();

        return _sut.Open(DatFilePath, access).Value;
    }

    /// <summary>The records the font step looks at, short ones with one number each, and the two new fonts.</summary>
    private void CreateSmallDatWithFontsWithoutPolishLetters()
    {
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, SharedStylesFileId, [1, 0xE9, 6, 0, 0, 0xFD, 0, 0, 0x42], Version, Iteration);
        _sut.PutBackSubfileData(handle, DeedLogFileId, [1, 0xE9, 6, 0, 0, 0x28, 0, 0, 0x42], Version, Iteration);
        _sut.PutBackSubfileData(handle, DefaultFontFileId, [1, 0x28, 0, 0, 0x42, 2], Version, Iteration);
        _sut.PutBackSubfileData(handle, Verdana14FileId, [1], Version, Iteration);
        _sut.PutBackSubfileData(handle, Verdana16FileId, [1], Version, Iteration);
        _sut.Flush(handle).IsSuccess.ShouldBeTrue("precondition: the small DAT must hold the records");
        _sut.Close(handle);
    }

    /// <summary>
    /// The game file in the test folder can come from a game that already plays in Polish, with every font replaced.
    /// The step then has one number to replace all the same.
    /// </summary>
    private void PutAnOldFontNumberBack(string datFilePath)
    {
        int handle = _sut.Open(datFilePath, DatFileAccess.ReadWrite).Value;
        (int size, int iteration) = _sut.GetAllSubfileSizes(handle)[SharedStylesFileId];
        byte[] styles = _sut.GetSubfileData(handle, SharedStylesFileId, size).Value;
        ReadOnlySpan<byte> verdana16 = [0xE9, 6, 0, 0, 0x18, 0, 0, 0x42];
        int property = styles.AsSpan().IndexOf(verdana16);
        if (property >= 0)
        {
            styles[property + sizeof(int)] = 0xFD;
            _sut.ReplaceSubFile(
                handle, SharedStylesFileId, size, styles, _sut.GetSubfileVersion(handle, SharedStylesFileId), iteration);
        }

        _sut.Flush(handle);
        _sut.Close(handle);
    }

    private Dictionary<int, (int Size, int Iteration, int Version)> ListRecords(string datFilePath)
    {
        int handle = _sut.Open(datFilePath, DatFileAccess.Read).Value;
        Dictionary<int, (int Size, int Iteration)> sizes = _sut.GetAllSubfileSizes(handle);
        Dictionary<int, (int Size, int Iteration, int Version)> records = sizes.Keys.ToDictionary(
            fileId => fileId,
            fileId => (sizes[fileId].Size, sizes[fileId].Iteration, _sut.GetSubfileVersion(handle, fileId)));
        _sut.Close(handle);

        return records;
    }

    /// <summary>The content of each record that can name a font.</summary>
    private Dictionary<int, byte[]> ReadFontRecords(string datFilePath)
    {
        int handle = _sut.Open(datFilePath, DatFileAccess.Read).Value;
        Dictionary<int, (int Size, int Iteration)> records = _sut.GetAllSubfileSizes(handle);
        Dictionary<int, byte[]> fontRecords = records.Keys
            .Where(GameFontRule.CanNameFont)
            .ToDictionary(fileId => fileId, fileId => _sut.GetSubfileData(handle, fileId, records[fileId].Size).Value);
        _sut.Close(handle);

        return fontRecords;
    }

    private static int[] FontRecordsToChange(Dictionary<int, byte[]> fontRecords) =>
        fontRecords.Keys.Where(fileId => GameFontRule.Replace(fileId, fontRecords[fileId], _ => true).NewData is not null).ToArray();

    private void DenyReading()
    {
        FileInfo dat = new(DatFilePath);
        FileSecurity rights = dat.GetAccessControl();
        rights.AddAccessRule(new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny));
        dat.SetAccessControl(rights);
    }

    /// <summary>Leaves a DAT whose save stopped after its mark was set, with the journal that can finish it.</summary>
    private void SaveOnAFullDisk()
    {
        int handle = OpenSmallDat(DatFileAccess.ReadWrite);
        _sut.PutBackSubfileData(handle, TextFileId, new byte[LargeSize], Version, Iteration);

        using (new FullDisk())
        {
            _sut.Flush(handle);
            _sut.Close(handle);
        }

        BinaryPrimitives.ReadUInt32LittleEndian(File.ReadAllBytes(DatFilePath).AsSpan(StoppedWriteMarkOffset))
            .ShouldNotBe(0u, "precondition: the save must stop half way, or this proves nothing");
    }

    /// <summary>What a program that opens the file after the save finds. The list of an open file does not show its changes.</summary>
    private Dictionary<int, (int Size, int Iteration)> SaveAndListSubfiles(int handle)
    {
        _sut.Flush(handle);
        _sut.Close(handle);

        return _sut.GetAllSubfileSizes(_sut.Open(DatFilePath, DatFileAccess.Read).Value);
    }
}

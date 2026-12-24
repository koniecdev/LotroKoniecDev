using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Tests.Unit.Shared;

namespace LotroKoniecDev.Tests.Unit.Tests.Models;

/// <summary>
/// The file size a DAT superblock records, which the clean start compares with the length on disk (spec 0022),
/// and the mark of a save that was stopped while it changed the file (ADR-0085).
/// </summary>
public sealed class DatFileHeaderTests
{
    [Theory]
    [InlineData(1_989_165_432u)]
    [InlineData(1_910_505_472u)]
    [InlineData(0u)]
    [InlineData(uint.MaxValue)]
    public void ReadRecordedFileLength_ADatHeader_ReturnsTheRecordedLength(uint recordedLength)
    {
        // Arrange
        byte[] fileStart = TestDataFactory.CreateDatFileStart(recordedLength);

        // Act
        long? result = DatFileHeader.ReadRecordedFileLength(fileStart);

        // Assert
        result.ShouldBe((long)recordedLength);
    }

    [Fact]
    public void ReadRecordedFileLength_TheBytesOfARealGameFile_ReturnsItsLengthOnDisk()
    {
        // Arrange: magic, block size and file size as they sit at 0x140 of the 1,989,165,432-byte game file in Tests.E2E.
        byte[] fileStart = TestDataFactory.CreateDatFileStart(Convert.FromHexString("425400000001000078419076"));

        // Act
        long? result = DatFileHeader.ReadRecordedFileLength(fileStart);

        // Assert
        result.ShouldBe(1_989_165_432);
    }

    [Fact]
    public void ReadRecordedFileLength_MoreBytesThanTheHeader_ReadsOnlyTheHeader()
    {
        // Arrange
        byte[] fileStart = TestDataFactory.CreateDatFileStart(1000u, length: 4096);
        Array.Fill(fileStart, (byte)0xFF, TestDataFactory.DatHeaderEnd, fileStart.Length - TestDataFactory.DatHeaderEnd);

        // Act
        long? result = DatFileHeader.ReadRecordedFileLength(fileStart);

        // Assert
        result.ShouldBe(1000);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0x4254u)]
    [InlineData(0x5443u)]
    [InlineData(0x0001_5442u)]
    public void ReadRecordedFileLength_AWrongMagic_ReturnsNull(uint magic)
    {
        // Arrange
        byte[] fileStart = TestDataFactory.CreateDatFileStart(1000u, magic);

        // Act
        long? result = DatFileHeader.ReadRecordedFileLength(fileStart);

        // Assert
        result.ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0x143)]
    [InlineData(TestDataFactory.DatHeaderEnd - 1)]
    public void ReadRecordedFileLength_TooFewBytes_ReturnsNull(int length)
    {
        // Arrange: a file the launcher cut short before the header, or one that is no DAT at all.
        byte[] fileStart = TestDataFactory.CreateDatFileStart(1000u, length: length);

        // Act
        long? result = DatFileHeader.ReadRecordedFileLength(fileStart);

        // Assert
        result.ShouldBeNull();
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(0x0100_0000u)]
    [InlineData(0x509F_BE33u)]
    [InlineData(uint.MaxValue)]
    public void HasStoppedWrite_AMark_ReturnsTrue(uint mark)
    {
        // Arrange: 0x509FBE33 is the mark that the game's launcher left when it was killed inside a save (#1800).
        byte[] fileStart = TestDataFactory.CreateDatFileStartWithMark(mark);

        // Act
        bool result = DatFileHeader.HasStoppedWrite(fileStart);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void HasStoppedWrite_NoMark_ReturnsFalse()
    {
        // Arrange: every other byte after the magic is set, so only the four bytes of the mark can give this answer.
        byte[] fileStart = TestDataFactory.CreateDatFileStartWithMark(stoppedWriteMark: 0, length: 4096);
        fileStart.AsSpan((TestDataFactory.DatHeaderMagicOffset + sizeof(uint))..TestDataFactory.StoppedWriteMarkOffset).Fill(0xFF);
        fileStart.AsSpan(TestDataFactory.StoppedWriteMarkEnd..).Fill(0xFF);

        // Act
        bool result = DatFileHeader.HasStoppedWrite(fileStart);

        // Assert
        result.ShouldBeFalse();
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0x4254u)]
    [InlineData(0x5443u)]
    [InlineData(0x0001_5442u)]
    public void HasStoppedWrite_AWrongMagic_ReturnsFalse(uint magic)
    {
        // Arrange
        byte[] fileStart = TestDataFactory.CreateDatFileStartWithMark(stoppedWriteMark: 1, magic);

        // Act
        bool result = DatFileHeader.HasStoppedWrite(fileStart);

        // Assert
        result.ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0x143)]
    [InlineData(TestDataFactory.DatHeaderEnd)]
    [InlineData(TestDataFactory.StoppedWriteMarkEnd - 1)]
    public void HasStoppedWrite_TooFewBytes_ReturnsFalse(int length)
    {
        // Arrange
        byte[] fileStart = TestDataFactory.CreateDatFileStartWithMark(uint.MaxValue, length: length);

        // Act
        bool result = DatFileHeader.HasStoppedWrite(fileStart);

        // Assert
        result.ShouldBeFalse();
    }
}

using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Tests.Unit.Shared;

namespace LotroKoniecDev.Tests.Unit.Tests.Models;

/// <summary>
/// The file size a DAT superblock records, which the clean start compares with the length on disk (spec 0022).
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
}

using System.Buffers.Binary;

namespace LotroKoniecDev.Domain.Models;

/// <summary>
/// The part of a DAT file's superblock that records the size of the whole file. A complete file holds as many
/// bytes as its header records. The launcher writes the size before the bytes, so a write that stopped early
/// leaves a file shorter than its header says.
/// </summary>
public static class DatFileHeader
{
    /// <summary>How many bytes from the start of a DAT file <see cref="ReadRecordedFileLength"/> needs.</summary>
    public const int BytesNeeded = FileLengthOffset + sizeof(uint);

    private const int MagicOffset = 0x140;

    private const uint Magic = 0x5442;

    private const int FileLengthOffset = 0x148;

    /// <param name="fileStart">The first bytes of the file. Bytes after the first <see cref="BytesNeeded"/> are not read.</param>
    /// <returns>The file size the header records, or <c>null</c> when the bytes are too few or hold no DAT header.</returns>
    public static long? ReadRecordedFileLength(ReadOnlySpan<byte> fileStart)
    {
        if (fileStart.Length < BytesNeeded || BinaryPrimitives.ReadUInt32LittleEndian(fileStart[MagicOffset..]) != Magic)
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(fileStart[FileLengthOffset..]);
    }
}

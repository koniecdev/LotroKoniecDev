using System.Buffers.Binary;

namespace LotroKoniecDev.Domain.Models;

/// <summary>
/// The parts of a DAT file's superblock that tell whether the file is complete. A complete file holds as many
/// bytes as its header records. The launcher writes the size before the bytes, so a write that stopped early
/// leaves a file shorter than its header says. A save that was stopped while it changed the file leaves a mark
/// in the header (ADR-0085).
/// </summary>
public static class DatFileHeader
{
    /// <summary>How many bytes from the start of a DAT file <see cref="ReadRecordedFileLength"/> needs.</summary>
    public const int BytesNeeded = FileLengthOffset + sizeof(uint);

    /// <summary>How many bytes from the start of a DAT file <see cref="HasStoppedWrite"/> needs.</summary>
    public const int StoppedWriteBytesNeeded = StoppedWriteMarkOffset + sizeof(uint);

    private const int MagicOffset = 0x140;

    private const uint Magic = 0x5442;

    private const int FileLengthOffset = 0x148;

    private const int StoppedWriteMarkOffset = 0x16C;

    /// <param name="fileStart">The first bytes of the file. Bytes after the first <see cref="BytesNeeded"/> are not read.</param>
    /// <returns>The file size the header records, or <c>null</c> when the bytes are too few or hold no DAT header.</returns>
    public static long? ReadRecordedFileLength(ReadOnlySpan<byte> fileStart)
    {
        if (fileStart.Length < BytesNeeded || !HasMagic(fileStart))
        {
            return null;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(fileStart[FileLengthOffset..]);
    }

    /// <summary>
    /// Whether a save was stopped while it changed the file. Such a file still opens, but thousands of its
    /// subfiles are missing from the list until the save is finished.
    /// </summary>
    /// <param name="fileStart">The first bytes of the file. Bytes after the first <see cref="StoppedWriteBytesNeeded"/> are not read.</param>
    /// <returns><c>false</c> also when the bytes are too few or hold no DAT header.</returns>
    public static bool HasStoppedWrite(ReadOnlySpan<byte> fileStart) =>
        fileStart.Length >= StoppedWriteBytesNeeded
        && HasMagic(fileStart)
        && BinaryPrimitives.ReadUInt32LittleEndian(fileStart[StoppedWriteMarkOffset..]) != 0;

    private static bool HasMagic(ReadOnlySpan<byte> fileStart) =>
        BinaryPrimitives.ReadUInt32LittleEndian(fileStart[MagicOffset..]) == Magic;
}

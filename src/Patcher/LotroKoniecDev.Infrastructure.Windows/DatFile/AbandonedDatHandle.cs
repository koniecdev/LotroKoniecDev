using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LotroKoniecDev.Infrastructure.Windows.DatFile;

/// <summary>
/// The Windows handle that <c>datexport.dll</c> leaves open when it closes a DAT whose save failed. The library
/// forgets it, so the file would stay locked for the game's launcher and for our next patch until our process
/// ends (ADR-0085 §4).
/// </summary>
internal static partial class AbandonedDatHandle
{
    private const uint DiskFile = 1;

    private const uint OpenExisting = 3;

    /// <summary>Windows numbers the handles of a process in steps of four.</summary>
    private const int HandleStep = 4;

    /// <summary>
    /// Far above what our programs use. The search takes milliseconds, and runs only when the file is still locked
    /// after its close.
    /// </summary>
    private const int LastHandle = 0x40000;

    /// <summary>
    /// Closes every handle of this process to the file, but only when the file is locked. Call it after the library
    /// closed the file, when no code of ours has it open.
    /// </summary>
    internal static void Close(string datFilePath)
    {
        if (!IsLocked(datFilePath) || !TryIdentify(datFilePath, out FileInformation dat))
        {
            return;
        }

        for (nint handle = HandleStep; handle <= LastHandle; handle += HandleStep)
        {
            // Only a disk file is asked for its number: the same question to a pipe waits for the read that uses it.
            if (GetFileType(handle) == DiskFile
                && GetFileInformationByHandle(handle, out FileInformation other)
                && other.IsSameFileAs(dat))
            {
                _ = CloseHandle(handle);
            }
        }
    }

    private static bool IsLocked(string datFilePath)
    {
        try
        {
            using (new FileStream(datFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
            }

            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>
    /// Asks Windows which file it is. A handle that asks for no access opens a locked file too. It is closed before the
    /// search starts, so the search cannot find it.
    /// </summary>
    private static bool TryIdentify(string datFilePath, out FileInformation information)
    {
        using SafeFileHandle datFile = CreateFileW(
            datFilePath, 0, FileShare.ReadWrite | FileShare.Delete, 0, OpenExisting, 0, 0);
        if (datFile.IsInvalid)
        {
            information = default;
            return false;
        }

        return GetFileInformationByHandle(datFile.DangerousGetHandle(), out information);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string path, uint access, FileShare share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(nint handle, out FileInformation information);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>Windows' <c>BY_HANDLE_FILE_INFORMATION</c>: 13 numbers of 32 bits.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private readonly struct FileInformation
    {
        [FieldOffset(28)]
        private readonly uint _volumeSerialNumber;

        [FieldOffset(44)]
        private readonly uint _fileIndexHigh;

        [FieldOffset(48)]
        private readonly uint _fileIndexLow;

        public bool IsSameFileAs(FileInformation other) =>
            _volumeSerialNumber == other._volumeSerialNumber
            && _fileIndexHigh == other._fileIndexHigh
            && _fileIndexLow == other._fileIndexLow;
    }
}

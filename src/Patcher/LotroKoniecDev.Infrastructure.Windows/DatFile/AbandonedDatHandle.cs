using System.Runtime.InteropServices;
using LotroKoniecDev.Primitives.Constants;
using Microsoft.Win32.SafeHandles;

namespace LotroKoniecDev.Infrastructure.Windows.DatFile;

/// <summary>
/// The Windows handles that <c>datexport.dll</c> leaves open when it closes a DAT whose save failed, and when an open
/// throws. The library forgets them, so the files would stay locked for the game's launcher and for our next patch
/// until our process ends (ADR-0085 §4).
/// </summary>
internal static partial class AbandonedDatHandle
{
    private const uint DiskFile = 1;

    private const uint OpenExisting = 3;

    /// <summary>Windows numbers the handles of a process in steps of four.</summary>
    private const int HandleStep = 4;

    /// <summary>
    /// Far above what our programs use. The search takes milliseconds, and runs only when a file is still open after a
    /// close or a failed open.
    /// </summary>
    private const int LastHandle = 0x40000;

    /// <summary>
    /// Closes every handle of this process to a locked DAT. Call it after the library closed the DAT, when no code of
    /// ours locks the file: a handle that .NET owns must never be closed here, because .NET closes its number again
    /// later, and that number can then belong to another file.
    /// </summary>
    internal static void Close(string datFilePath) =>
        CloseWhenRefused(datFilePath, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>
    /// Closes every handle of this process to a DAT and to its journal. Call it after an open of the library threw, when
    /// no code of ours has either file open. The library reads both with a share that lets others read, so any open
    /// handle counts here, not only one that locks the file.
    /// </summary>
    internal static void CloseAfterFailedOpen(string datFilePath)
    {
        CloseWhenRefused(datFilePath, FileShare.None);
        CloseWhenRefused(datFilePath + DatFileConstants.JournalSuffix, FileShare.None);
    }

    /// <summary>Closes every handle of this process to the file, but only when an open that shares this much is refused.</summary>
    private static void CloseWhenRefused(string filePath, FileShare share)
    {
        if (!IsRefused(filePath, share) || !TryIdentify(filePath, out FileInformation file))
        {
            return;
        }

        for (nint handle = HandleStep; handle <= LastHandle; handle += HandleStep)
        {
            // Only a disk file is asked for its number: the same question to a pipe waits for the read that uses it.
            if (GetFileType(handle) == DiskFile
                && GetFileInformationByHandle(handle, out FileInformation other)
                && other.IsSameFileAs(file))
            {
                _ = CloseHandle(handle);
            }
        }
    }

    private static bool IsRefused(string filePath, FileShare share)
    {
        try
        {
            using (new FileStream(filePath, FileMode.Open, FileAccess.Read, share))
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
    private static bool TryIdentify(string filePath, out FileInformation information)
    {
        using SafeFileHandle file = CreateFileW(
            filePath, 0, FileShare.ReadWrite | FileShare.Delete, 0, OpenExisting, 0, 0);
        if (file.IsInvalid)
        {
            information = default;
            return false;
        }

        return GetFileInformationByHandle(file.DangerousGetHandle(), out information);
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

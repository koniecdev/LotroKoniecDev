using System.Runtime.InteropServices;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Infrastructure.Windows.DatFile;

/// <summary>
/// Managed access to LOTRO DAT files, on top of the native datexport.dll.
/// </summary>
public sealed class DatFileHandler : IDatFileHandler, IDatVersionReader
{
    private readonly IWriteAccessChecker _writeAccessChecker;
    private readonly Lock _lock = new();
    private readonly Dictionary<int, string> _openFilePaths = [];
    private bool _disposed;

    /// <param name="access">
    /// <see cref="DatFileAccess.Read"/> asks for no write permission, so it opens the Program Files
    /// DAT without elevation (#629). Only a file with a stopped write needs that permission for a read too.
    /// </param>
    public Result<int> Open(string datFilePath, DatFileAccess access)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(datFilePath);

        if (!File.Exists(datFilePath))
        {
            return Result.Failure<int>(DomainErrors.DatFile.NotFound(datFilePath));
        }

        Result stoppedWrite = FinishStoppedWrite(datFilePath);
        if (stoppedWrite.IsFailure)
        {
            return Result.Failure<int>(stoppedWrite.Error);
        }

        const int requestedHandle = 0;
        byte[] datIdStamp = new byte[64];
        byte[] firstIterGuid = new byte[64];

        try
        {
            uint openFlags = access switch
            {
                DatFileAccess.ReadWrite => WriteFlagsFor(datFilePath),
                _ => DatExportNative.OpenFlagsRead
            };

            int result = DatExportNative.OpenDatFileEx2(
                requestedHandle,
                datFilePath,
                openFlags,
                out _,
                out _,
                out _,
                out _,
                out _,
                datIdStamp,
                firstIterGuid);

            if (result != requestedHandle)
            {
                return Result.Failure<int>(DomainErrors.DatFile.CannotOpen(datFilePath));
            }

            lock (_lock)
            {
                _openFilePaths[result] = datFilePath;
            }

            return Result.Success(result);
        }
        catch (Exception ex)
        {
            return Result.Failure<int>(ExplainOpenException(datFilePath, ex));
        }
    }

    /// <summary>
    /// Reads the DAT and game-data version numbers. It opens the file read-only and closes it at once.
    /// </summary>
    public Result<DatVersionInfo> ReadVersion(string datFilePath)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(datFilePath);

        if (!File.Exists(datFilePath))
        {
            return Result.Failure<DatVersionInfo>(DomainErrors.DatFile.NotFound(datFilePath));
        }

        const int requestedHandle = 1;
        byte[] datIdStamp = new byte[64];
        byte[] firstIterGuid = new byte[64];

        try
        {
            int result = DatExportNative.OpenDatFileEx2(
                requestedHandle,
                datFilePath,
                DatExportNative.OpenFlagsRead,
                out _,
                out _,
                out int vnumDatFile,
                out int vnumGameData,
                out _,
                datIdStamp,
                firstIterGuid);

            if (result != requestedHandle)
            {
                return Result.Failure<DatVersionInfo>(DomainErrors.DatFile.CannotOpen(datFilePath));
            }

            DatExportNative.CloseDatFile(result);

            return Result.Success(new DatVersionInfo(vnumDatFile, vnumGameData));
        }
        catch (Exception ex)
        {
            return Result.Failure<DatVersionInfo>(ExplainOpenException(datFilePath, ex));
        }
    }

    public Dictionary<int, (int Size, int Iteration)> GetAllSubfileSizes(int handle)
    {
        ThrowIfDisposed();
        ValidateHandle(handle);

        int count = DatExportNative.GetNumSubfiles(handle);

        if (count <= 0)
        {
            return [];
        }

        int[] fileIds = new int[count];
        int[] sizes = new int[count];
        int[] iterations = new int[count];

        DatExportNative.GetSubfileSizes(handle, fileIds, sizes, iterations, 0, count);

        Dictionary<int, (int, int)> result = new(count);

        for (int i = 0; i < count; i++)
        {
            result[fileIds[i]] = (sizes[i], iterations[i]);
        }

        return result;
    }

    public int GetSubfileVersion(int handle, int fileId)
    {
        ThrowIfDisposed();
        ValidateHandle(handle);

        return DatExportNative.GetSubfileVersion(handle, fileId);
    }

    public Result<byte[]> GetSubfileData(int handle, int fileId, int size)
    {
        ThrowIfDisposed();
        ValidateHandle(handle);

        if (size <= 0)
        {
            return Result.Failure<byte[]>(
                DomainErrors.DatFile.ReadError(fileId, "Invalid size (must be positive)"));
        }

        IntPtr buffer = IntPtr.Zero;

        try
        {
            buffer = Marshal.AllocHGlobal(size);
            DatExportNative.GetSubfileData(handle, fileId, buffer, 0, out _);

            byte[] data = new byte[size];
            Marshal.Copy(buffer, data, 0, size);

            return Result.Success(data);
        }
        catch (OutOfMemoryException)
        {
            return Result.Failure<byte[]>(
                DomainErrors.DatFile.ReadError(fileId, $"Out of memory allocating {size} bytes"));
        }
        catch (Exception ex)
        {
            return Result.Failure<byte[]>(
                DomainErrors.DatFile.ReadError(fileId, ex.Message));
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    /// <param name="fileId">The subfile to write. It must already exist in the DAT.</param>
    /// <param name="data">The new content. It must not be null or empty.</param>
    /// <param name="version">The version to give the subfile after the write.</param>
    /// <param name="iteration">The iteration number to give the subfile after the write.</param>
    public Result PutSubfileData(int handle, int fileId, byte[] data, int version, int iteration) =>
        WriteSubfile(handle, fileId, data, version, iteration, deleteFirst: true);

    /// <param name="fileId">The subfile to write. It may be missing from the DAT.</param>
    /// <param name="data">The old content. It must not be null or empty.</param>
    /// <param name="version">The version to give the subfile after the write.</param>
    /// <param name="iteration">The iteration number to give the subfile after the write.</param>
    public Result PutBackSubfileData(int handle, int fileId, byte[] data, int version, int iteration) =>
        WriteSubfile(handle, fileId, data, version, iteration, deleteFirst: false);

    public Result Flush(int handle)
    {
        ThrowIfDisposed();
        ValidateHandle(handle);

        // The first call returns success also when the library could not change the DAT. Only a second call shows
        // it, because it then fails (ADR-0085).
        bool isSaved = DatExportNative.Flush(handle) > 0 && DatExportNative.Flush(handle) > 0;

        return isSaved ? Result.Success() : Result.Failure(DomainErrors.DatFile.SaveFailed);
    }

    public void Close(int handle)
    {
        if (_disposed)
        {
            return;
        }

        string? datFilePath;
        lock (_lock)
        {
            if (!_openFilePaths.Remove(handle, out datFilePath))
            {
                return;
            }
        }

        CloseNative(handle, datFilePath);
    }

    public Result FinishStoppedWrite(string datFilePath)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(datFilePath);

        if (!HasStoppedWrite(datFilePath))
        {
            return Result.Success();
        }

        const int requestedHandle = 1;

        try
        {
            int result = DatExportNative.OpenDatFileEx2(
                requestedHandle,
                datFilePath,
                DatExportNative.OpenFlagsReadWriteJournaled,
                out _,
                out _,
                out _,
                out _,
                out _,
                new byte[64],
                new byte[64]);

            if (result != requestedHandle)
            {
                return Result.Failure(DomainErrors.DatFile.StoppedWriteNotFinished(datFilePath));
            }

            CloseNative(result, datFilePath);
        }
        catch (Exception ex)
        {
            return Result.Failure(ExplainOpenException(datFilePath, ex));
        }

        return HasStoppedWrite(datFilePath)
            ? Result.Failure(DomainErrors.DatFile.StoppedWriteNotFinished(datFilePath))
            : Result.Success();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        KeyValuePair<int, string>[] filesToClose;
        lock (_lock)
        {
            filesToClose = [.. _openFilePaths];
            _openFilePaths.Clear();
            _disposed = true;
        }

        foreach ((int handle, string datFilePath) in filesToClose)
        {
            CloseNative(handle, datFilePath);
        }
    }

    public DatFileHandler(IWriteAccessChecker writeAccessChecker)
    {
        ArgumentNullException.ThrowIfNull(writeAccessChecker);
        _writeAccessChecker = writeAccessChecker;
    }

    /// <summary>
    /// Closes the file, also when the library cannot save it: its own close then stops before it closes the file.
    /// </summary>
    private static void CloseNative(int handle, string datFilePath)
    {
        try
        {
            DatExportNative.CloseDatFile(handle);
            AbandonedDatHandle.Close(datFilePath);
        }
        catch
        {
            // A failure to close tells us nothing useful here, so it is ignored.
        }
    }

    private static Error ExplainOpenException(string datFilePath, Exception exception) =>
        DomainErrors.DatFile.CannotOpen(exception is DllNotFoundException
            ? $"{datFilePath}: datexport.dll not found. Ensure the DLL is in the application directory."
            : $"{datFilePath}: {exception.Message}");

    /// <summary>
    /// Reads only the start of the file, never through <c>datexport.dll</c>. A header it cannot read counts as no
    /// stopped write, so the open that follows gives its own answer about a file that is missing, held or refused.
    /// The same goes for a path Windows cannot read: it can come from <c>config.json</c>, which any program can change.
    /// </summary>
    private static bool HasStoppedWrite(string datFilePath)
    {
        try
        {
            using FileStream stream = new(datFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> fileStart = stackalloc byte[DatFileHeader.StoppedWriteBytesNeeded];
            int read = stream.ReadAtLeast(fileStart, fileStart.Length, throwOnEndOfStream: false);
            return DatFileHeader.HasStoppedWrite(fileStart[..read]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The journal is a new file next to the DAT. In a folder that refuses new files a journaled save writes
    /// nothing, so the DAT is written there without one. Any other problem, such as a full disk, keeps the journal,
    /// because a write without one can then break the file (ADR-0085 §6).
    /// </summary>
    private uint WriteFlagsFor(string datFilePath)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(datFilePath)) ?? string.Empty;

        return _writeAccessChecker.RefusesNewFiles(folder)
            ? DatExportNative.OpenFlagsReadWrite
            : DatExportNative.OpenFlagsReadWriteJournaled;
    }

    private Result WriteSubfile(int handle, int fileId, byte[] data, int version, int iteration, bool deleteFirst)
    {
        ThrowIfDisposed();
        ValidateHandle(handle);
        ArgumentNullException.ThrowIfNull(data);

        if (data.Length == 0)
        {
            return Result.Failure(
                DomainErrors.DatFile.WriteError(fileId, "Cannot write empty data"));
        }

        IntPtr buffer = IntPtr.Zero;

        try
        {
            buffer = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, buffer, data.Length);

            if (deleteFirst)
            {
                int purgeResult = DatExportNative.PurgeSubfileData(handle, fileId);
                if (purgeResult < 0)
                {
                    return Result.Failure(DomainErrors.DatFile.DeleteRefused(fileId));
                }
            }

            int result = DatExportNative.PutSubfileData(
                handle,
                fileId,
                buffer,
                0,
                data.Length,
                version,
                iteration,
                0);
            if (result <= 0)
            {
                return Result.Failure(
                    DomainErrors.DatFile.WriteError(fileId, $"PutSubfileData failed with code {result}"));
            }
            return Result.Success();
        }
        catch (OutOfMemoryException)
        {
            return Result.Failure(
                DomainErrors.DatFile.WriteError(fileId, $"Out of memory allocating {data.Length} bytes"));
        }
        catch (Exception ex)
        {
            return Result.Failure(
                DomainErrors.DatFile.WriteError(fileId, ex.Message));
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void ValidateHandle(int handle)
    {
        bool isValid;
        lock (_lock)
        {
            isValid = _openFilePaths.ContainsKey(handle);
        }

        if (!isValid)
        {
            throw new ArgumentException($"Invalid or closed file handle: {handle}", nameof(handle));
        }
    }
}

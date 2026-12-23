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

        // A header that cannot be read can hide the mark. The library cannot open such a file either, so nothing is
        // lost, and a file that gets free a moment later is never read half-changed.
        if (HasStoppedWrite(datFilePath) is not { } hasStoppedWrite)
        {
            return Result.Failure<int>(DomainErrors.DatFile.CannotOpen(datFilePath));
        }

        if (hasStoppedWrite)
        {
            Result finished = FinishMarkedFile(datFilePath);
            if (finished.IsFailure)
            {
                return Result.Failure<int>(finished.Error);
            }
        }

        const int requestedHandle = 0;

        try
        {
            uint openFlags = access switch
            {
                DatFileAccess.ReadWrite => WriteFlagsFor(datFilePath),
                _ => DatExportNative.OpenFlagsRead
            };

            int result = OpenNative(requestedHandle, datFilePath, openFlags, out _);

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

        try
        {
            int result = OpenNative(requestedHandle, datFilePath, DatExportNative.OpenFlagsRead, out DatVersionInfo version);

            if (result != requestedHandle)
            {
                return Result.Failure<DatVersionInfo>(DomainErrors.DatFile.CannotOpen(datFilePath));
            }

            DatExportNative.CloseDatFile(result);

            return Result.Success(version);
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
            int read = DatExportNative.GetSubfileData(handle, fileId, buffer, 0, out _);
            if (read != size)
            {
                return Result.Failure<byte[]>(
                    DomainErrors.DatFile.ReadError(fileId, $"GetSubfileData returned {read} instead of {size}"));
            }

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

        return HasStoppedWrite(datFilePath) is true ? FinishMarkedFile(datFilePath) : Result.Success();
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

    /// <summary>Opens the file. An open that throws leaves the file and its journal open, so both are closed first.</summary>
    private static int OpenNative(int handle, string datFilePath, uint flags, out DatVersionInfo version)
    {
        try
        {
            int result = DatExportNative.OpenDatFileEx2(
                handle,
                datFilePath,
                flags,
                out _,
                out _,
                out int vnumDatFile,
                out int vnumGameData,
                out _,
                new byte[64],
                new byte[64]);
            version = new DatVersionInfo(vnumDatFile, vnumGameData);

            return result;
        }
        catch
        {
            AbandonedDatHandle.Close(datFilePath);
            AbandonedDatHandle.CloseJournal(datFilePath);
            throw;
        }
    }

    /// <summary>
    /// Closes the file, also when the library cannot save it: its own close then stops before it closes the file.
    /// </summary>
    private static void CloseNative(int handle, string datFilePath)
    {
        try
        {
            DatExportNative.CloseDatFile(handle);
        }
        catch
        {
            // A failure to close tells us nothing useful here, so it is ignored.
        }

        AbandonedDatHandle.Close(datFilePath);
    }

    /// <summary>Finishes the save of a file that has the mark. The open does the work.</summary>
    private static Result FinishMarkedFile(string datFilePath)
    {
        const int requestedHandle = 1;

        try
        {
            int result = OpenNative(requestedHandle, datFilePath, DatExportNative.OpenFlagsReadWriteJournaled, out _);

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

        return HasStoppedWrite(datFilePath) is false
            ? Result.Success()
            : Result.Failure(DomainErrors.DatFile.StoppedWriteNotFinished(datFilePath));
    }

    private static Error ExplainOpenException(string datFilePath, Exception exception) =>
        DomainErrors.DatFile.CannotOpen(exception is DllNotFoundException
            ? $"{datFilePath}: datexport.dll not found. Ensure the DLL is in the application directory."
            : $"{datFilePath}: {exception.Message}");

    /// <summary>
    /// Reads only the start of the file, never through <c>datexport.dll</c>. The path can come from <c>config.json</c>,
    /// which any program can change, so a path Windows cannot read is no exception here.
    /// </summary>
    /// <returns><c>null</c> when the header cannot be read: the file is missing, held or refused.</returns>
    private static bool? HasStoppedWrite(string datFilePath)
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
            return null;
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

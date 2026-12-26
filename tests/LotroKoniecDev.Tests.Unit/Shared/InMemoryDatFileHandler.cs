using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Tests.Unit.Shared;

/// <summary>
/// A DAT kept in memory, for tests that follow one DAT through a patch, a game update and the next
/// launches. A write keeps the version and iteration it is given, as datexport does, and like datexport
/// it refuses a second open while the file is still open. The test plays SSG's part: it replaces a
/// subfile with a new iteration, or removes it. No launch is killed here, so there is never a stopped
/// write to finish.
/// </summary>
internal sealed class InMemoryDatFileHandler : IDatFileHandler
{
    private const int Handle = 1;
    private const int SubFileVersion = 1;

    private readonly Dictionary<int, (byte[] Data, int Version, int Iteration)> _subFiles = [];
    private Dictionary<int, (byte[] Data, int Version, int Iteration)> _subFilesAtOpen = [];
    private bool _isOpen;

    public int WriteCount { get; private set; }

    /// <summary>How often the file was opened for writing. Such an open changes the real file, also with no write after it.</summary>
    public int WriteOpenCount { get; private set; }

    /// <summary>What another program does to the file right before it is opened for writing.</summary>
    public Action? BeforeWriteOpen { get; set; }

    /// <summary>Makes every read-write open fail, as it does for a launch without elevation.</summary>
    public bool RefuseWriteAccess { get; set; }

    /// <summary>Makes every subfile write fail after the delete, so the subfile is gone until it is put back.</summary>
    public bool RefuseSubFileWrites { get; set; }

    /// <summary>The subfiles whose write fails after the delete, as <see cref="RefuseSubFileWrites"/> does for all.</summary>
    public HashSet<int> FailingWrites { get; } = [];

    /// <summary>The subfiles that cannot be deleted, so their write changes nothing.</summary>
    public HashSet<int> RefusedDeletes { get; } = [];

    /// <summary>The subfiles whose read brings another number of bytes than the list says.</summary>
    public HashSet<int> FailingReads { get; } = [];

    /// <summary>Makes the list of subfiles throw, as a fault in the native library does.</summary>
    public Exception? ListException { get; set; }

    /// <summary>Makes the save throw, as a fault in the native library does.</summary>
    public Exception? FlushException { get; set; }

    /// <summary>Makes every put back fail, so a failed write loses its subfile.</summary>
    public bool RefusePutBack { get; set; }

    /// <summary>Makes every save fail. The file then holds what it held when it was opened.</summary>
    public bool RefuseSave { get; set; }

    /// <summary>Adds a text subfile with one fragment, id 1, that holds <paramref name="text"/>.</summary>
    public void AddTextSubFile(int fileId, string text, int iteration)
        => _subFiles[fileId] = (TestDataFactory.CreateTextSubFileData(fileId, text), SubFileVersion, iteration);

    /// <summary>Adds a subfile of another kind, such as an image. The text patch never writes those.</summary>
    public void AddNonTextSubFile(int fileId, int iteration)
        => AddRecord(fileId, BitConverter.GetBytes(fileId), SubFileVersion, iteration);

    /// <summary>Adds a subfile with any content, such as a layout that names a font.</summary>
    public void AddRecord(int fileId, byte[] data, int version, int iteration)
        => _subFiles[fileId] = (data.ToArray(), version, iteration);

    /// <summary>What a game update does to a subfile it replaces: new content and a new iteration.</summary>
    public void ReplaceTextSubFile(int fileId, string text, int iteration) => AddTextSubFile(fileId, text, iteration);

    public void RemoveSubFile(int fileId) => _subFiles.Remove(fileId);

    public bool Holds(int fileId) => _subFiles.ContainsKey(fileId);

    public (byte[] Data, int Version, int Iteration) RecordOf(int fileId) => _subFiles[fileId];

    public string TextOf(int fileId, ulong fragmentId)
    {
        SubFile subFile = new();
        subFile.Parse(_subFiles[fileId].Data);

        return string.Join(DatFileConstants.PieceSeparator, subFile.Fragments[fragmentId].Pieces);
    }

    public Result<int> Open(string datFilePath, DatFileAccess access)
    {
        if (_isOpen || access == DatFileAccess.ReadWrite && RefuseWriteAccess)
        {
            return Result.Failure<int>(DomainErrors.DatFile.CannotOpen(datFilePath));
        }

        if (access == DatFileAccess.ReadWrite)
        {
            BeforeWriteOpen?.Invoke();
            WriteOpenCount++;
        }

        _isOpen = true;
        _subFilesAtOpen = new Dictionary<int, (byte[] Data, int Version, int Iteration)>(_subFiles);

        return Result.Success(Handle);
    }

    public Dictionary<int, (int Size, int Iteration)> GetAllSubfileSizes(int handle)
        => ListException is { } exception
            ? throw exception
            : _subFiles.ToDictionary(entry => entry.Key, entry => (entry.Value.Data.Length, entry.Value.Iteration));

    public int GetSubfileVersion(int handle, int fileId) => _subFiles[fileId].Version;

    public Result<byte[]> GetSubfileData(int handle, int fileId, int size)
        => _subFiles[fileId].Data is { } data && data.Length == size && !FailingReads.Contains(fileId)
            ? Result.Success(data.ToArray())
            : Result.Failure<byte[]>(DomainErrors.DatFile.ReadError(fileId, $"GetSubfileData did not return {size} bytes"));

    public Result PutSubfileData(int handle, int fileId, byte[] data, int version, int iteration)
    {
        if (RefusedDeletes.Contains(fileId))
        {
            return Result.Failure(DomainErrors.DatFile.DeleteRefused(fileId));
        }

        if (RefuseSubFileWrites || FailingWrites.Contains(fileId))
        {
            _subFiles.Remove(fileId);

            return Result.Failure(DomainErrors.DatFile.WriteError(fileId, "PutSubfileData failed with code 0"));
        }

        _subFiles[fileId] = (data.ToArray(), version, iteration);
        WriteCount++;

        return Result.Success();
    }

    public Result PutBackSubfileData(int handle, int fileId, byte[] data, int version, int iteration)
    {
        if (RefusePutBack)
        {
            return Result.Failure(DomainErrors.DatFile.WriteError(fileId, "PutSubfileData failed with code 0"));
        }

        _subFiles[fileId] = (data.ToArray(), version, iteration);

        return Result.Success();
    }

    public Result Flush(int handle)
    {
        if (FlushException is { } exception)
        {
            throw exception;
        }

        if (!RefuseSave)
        {
            return Result.Success();
        }

        _subFiles.Clear();

        foreach ((int fileId, (byte[] Data, int Version, int Iteration) subFile) in _subFilesAtOpen)
        {
            _subFiles[fileId] = subFile;
        }

        return Result.Failure(DomainErrors.DatFile.SaveFailed);
    }

    public Result FinishStoppedWrite(string datFilePath) => Result.Success();

    public void Close(int handle) => _isOpen = false;

    public void Dispose()
    {
    }
}

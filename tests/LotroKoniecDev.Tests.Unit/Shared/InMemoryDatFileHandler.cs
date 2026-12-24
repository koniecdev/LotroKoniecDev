using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Tests.Unit.Shared;

/// <summary>
/// A DAT kept in memory, for tests that follow one DAT through a patch, a game update and the next
/// launches. A write keeps the version and iteration it is given, as datexport does. The test plays
/// SSG's part: it replaces a subfile with a new iteration, or removes it. No launch is killed here, so
/// there is never a stopped write to finish.
/// </summary>
internal sealed class InMemoryDatFileHandler : IDatFileHandler
{
    private const int Handle = 1;
    private const int SubFileVersion = 1;

    private readonly Dictionary<int, (byte[] Data, int Version, int Iteration)> _subFiles = [];
    private Dictionary<int, (byte[] Data, int Version, int Iteration)> _subFilesAtOpen = [];

    public int WriteCount { get; private set; }

    /// <summary>Makes every read-write open fail, as it does for a launch without elevation.</summary>
    public bool RefuseWriteAccess { get; set; }

    /// <summary>Makes every subfile write fail after the delete, so the subfile is gone until it is put back.</summary>
    public bool RefuseSubFileWrites { get; set; }

    /// <summary>Makes every put back fail, so a failed write loses its subfile.</summary>
    public bool RefusePutBack { get; set; }

    /// <summary>Makes every save fail. The file then holds what it held when it was opened.</summary>
    public bool RefuseSave { get; set; }

    /// <summary>Adds a text subfile with one fragment, id 1, that holds <paramref name="text"/>.</summary>
    public void AddTextSubFile(int fileId, string text, int iteration)
        => _subFiles[fileId] = (TestDataFactory.CreateTextSubFileData(fileId, text), SubFileVersion, iteration);

    /// <summary>Adds a subfile of another kind, such as an image. The patcher never writes those.</summary>
    public void AddNonTextSubFile(int fileId, int iteration)
        => _subFiles[fileId] = (BitConverter.GetBytes(fileId), SubFileVersion, iteration);

    /// <summary>What a game update does to a subfile it replaces: new content and a new iteration.</summary>
    public void ReplaceTextSubFile(int fileId, string text, int iteration) => AddTextSubFile(fileId, text, iteration);

    public void RemoveSubFile(int fileId) => _subFiles.Remove(fileId);

    public string TextOf(int fileId, ulong fragmentId)
    {
        SubFile subFile = new();
        subFile.Parse(_subFiles[fileId].Data);

        return string.Join(DatFileConstants.PieceSeparator, subFile.Fragments[fragmentId].Pieces);
    }

    public Result<int> Open(string datFilePath, DatFileAccess access)
    {
        if (access == DatFileAccess.ReadWrite && RefuseWriteAccess)
        {
            return Result.Failure<int>(DomainErrors.DatFile.CannotOpen(datFilePath));
        }

        _subFilesAtOpen = new Dictionary<int, (byte[] Data, int Version, int Iteration)>(_subFiles);

        return Result.Success(Handle);
    }

    public Dictionary<int, (int Size, int Iteration)> GetAllSubfileSizes(int handle)
        => _subFiles.ToDictionary(entry => entry.Key, entry => (entry.Value.Data.Length, entry.Value.Iteration));

    public int GetSubfileVersion(int handle, int fileId) => _subFiles[fileId].Version;

    public Result<byte[]> GetSubfileData(int handle, int fileId, int size)
        => Result.Success(_subFiles[fileId].Data.ToArray());

    public Result PutSubfileData(int handle, int fileId, byte[] data, int version, int iteration)
    {
        if (RefuseSubFileWrites)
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

    public void Close(int handle)
    {
    }

    public void Dispose()
    {
    }
}

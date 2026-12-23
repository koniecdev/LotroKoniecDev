using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Application.Abstractions.DatFilesServices;

/// <summary>
/// The port the application layer uses to read and write a LOTRO DAT file.
/// </summary>
public interface IDatFileHandler : IDisposable
{
    /// <summary>
    /// Opens the file. When an earlier save was stopped while it changed the file, that save is finished first,
    /// also for a read, and a file that cannot be finished is refused (ADR-0085).
    /// </summary>
    Result<int> Open(string datFilePath, DatFileAccess access);

    /// <returns>Every subfile id in the archive, with its size and iteration number.</returns>
    Dictionary<int, (int Size, int Iteration)> GetAllSubfileSizes(int handle);

    int GetSubfileVersion(int handle, int fileId);

    /// <param name="size">How many bytes to read. Take it from <see cref="GetAllSubfileSizes"/>.</param>
    Result<byte[]> GetSubfileData(int handle, int fileId, int size);

    /// <summary>
    /// Replaces a subfile that is in the file. A failure other than <c>DeleteRefused</c> can leave the file without
    /// it, so write the old content back with <see cref="PutBackSubfileData"/> then.
    /// </summary>
    /// <param name="version">The version to give the subfile after the write.</param>
    /// <param name="iteration">The iteration number to give the subfile after the write.</param>
    Result PutSubfileData(int handle, int fileId, byte[] data, int version, int iteration);

    /// <summary>
    /// Writes a subfile without deleting it first, so it also works when <see cref="PutSubfileData"/> failed after
    /// its delete and the subfile is gone.
    /// </summary>
    Result PutBackSubfileData(int handle, int fileId, byte[] data, int version, int iteration);

    /// <summary>
    /// Saves every change made since the file was opened. After a failure the file can hold the old content, the
    /// new content or a half-done save, so the caller must not record the changes as written.
    /// </summary>
    Result Flush(int handle);

    /// <summary>Closes the file. Changes that <see cref="Flush"/> did not save are saved now, and no failure is reported.</summary>
    void Close(int handle);

    /// <summary>
    /// Finishes a save that was stopped while it changed the file, as <see cref="Open"/> does. Call it before the
    /// file is renamed or deleted: the save can be finished only while the file has its name and its journal is
    /// next to it. The file must not be open.
    /// </summary>
    /// <returns>Success also when there is nothing to finish, no file, or a file whose header cannot be read now.</returns>
    Result FinishStoppedWrite(string datFilePath);
}

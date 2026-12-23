using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Models;

namespace LotroKoniecDev.Application.Extensions;

public static class DatFileHandlerExtensions
{
    /// <param name="readOnly">
    /// Set this only when the caller never writes the subfile back. Otherwise the subfile is refused
    /// unless writing it unchanged gives exactly the bytes that were read, so no write can lose data
    /// the parser did not understand (#1194). The check is on by default, so a new writer cannot
    /// forget it.
    /// </param>
    public static Result<SubFile> LoadSubFile(
        this IDatFileHandler handler,
        int handle,
        int fileId,
        int size,
        bool loadVersion = false,
        bool readOnly = false)
    {
        Result<byte[]> dataResult = handler.GetSubfileData(handle, fileId, size);

        if (dataResult.IsFailure)
        {
            return Result.Failure<SubFile>(dataResult.Error);
        }

        try
        {
            SubFile subFile = new();

            if (loadVersion)
            {
                subFile.Version = handler.GetSubfileVersion(handle, fileId);
            }

            subFile.Parse(dataResult.Value);

            if (!readOnly && !subFile.Serialize().AsSpan().SequenceEqual(dataResult.Value))
            {
                return Result.Failure<SubFile>(DomainErrors.SubFile.NotWritableUnchanged(fileId));
            }

            return Result.Success(subFile);
        }
        catch (Exception ex)
        {
            return Result.Failure<SubFile>(
                DomainErrors.SubFile.ParseError(fileId, ex.Message));
        }
    }

    /// <summary>
    /// Replaces the content of one subfile. A write that fails may already have taken the old content
    /// out, and closing the file would save that, so the old bytes are then put back (ADR-0085 §5).
    /// </summary>
    /// <param name="size">The size the subfile has before the write.</param>
    /// <param name="version">The subfile's version. The write does not change it.</param>
    /// <param name="iteration">The subfile's iteration number. The write does not change it.</param>
    /// <returns>
    /// The error of the read of the old bytes or of the write, or <c>SubFileLost</c> when the old bytes could not be
    /// put back either.
    /// </returns>
    public static Result ReplaceSubFile(
        this IDatFileHandler handler,
        int handle,
        int fileId,
        int size,
        byte[] data,
        int version,
        int iteration)
    {
        Result<byte[]> oldDataResult = handler.GetSubfileData(handle, fileId, size);

        if (oldDataResult.IsFailure)
        {
            return Result.Failure(oldDataResult.Error);
        }

        Result writeResult = handler.PutSubfileData(handle, fileId, data, version, iteration);

        // After a refused delete the old content is still there, and a write that fails now could do harm of its own.
        if (writeResult.IsSuccess || writeResult.Error == DomainErrors.DatFile.DeleteRefused(fileId))
        {
            return writeResult;
        }

        Result putBackResult = handler.PutBackSubfileData(handle, fileId, oldDataResult.Value, version, iteration);

        return putBackResult.IsSuccess
            ? writeResult
            : Result.Failure(DomainErrors.DatFile.SubFileLost(fileId));
    }
}

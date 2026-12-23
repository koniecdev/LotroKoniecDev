using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Primitives.Enums;

namespace LotroKoniecDev.Application.Abstractions;

/// <summary>
/// Whether one file can be written, and why not. The default value means it can, so a test
/// substitute that nobody set up answers "writable".
/// </summary>
/// <param name="OsReason">The system's own words for the refusal.</param>
public readonly record struct DatFileWriteCheck(DatFileWriteRefusal Refusal, string? OsReason = null)
{
    /// <summary>
    /// Turns the refusal into an error that tells the player what to do (#1248). Launch prints the
    /// message inside its own sentences, so none of the messages says "try again".
    /// </summary>
    public Result ToResult(string datFilePath)
    {
        if (Refusal is DatFileWriteRefusal.None)
        {
            return Result.Success();
        }

        string fullPath = Path.GetFullPath(datFilePath);

        return Result.Failure(Refusal switch
        {
            DatFileWriteRefusal.ReadOnly => DomainErrors.DatFile.ReadOnly(fullPath),
            DatFileWriteRefusal.AccessDenied => DomainErrors.DatFile.WriteAccessDenied(fullPath),
            DatFileWriteRefusal.InUse => DomainErrors.DatFile.InUse(fullPath),
            DatFileWriteRefusal.NotFound => DomainErrors.DatFile.NotFound(fullPath),
            _ => DomainErrors.DatFile.CannotOpenForWriting(fullPath, OsReason)
        });
    }
}

public interface IWriteAccessChecker
{
    bool CanWriteTo(string directoryPath);

    /// <summary>
    /// Whether Windows refuses a new file in the folder for missing rights. A full disk or another I/O error is not
    /// such a refusal, although <see cref="CanWriteTo"/> says no then too.
    /// </summary>
    bool RefusesNewFiles(string directoryPath);

    /// <summary>
    /// Whether this process can add anything to the folder: a file, or a folder of its own to fill later. Tries
    /// a file first and then a folder, and deletes what it made.
    /// </summary>
    bool CanAddTo(string directoryPath);

    /// <summary>
    /// Reads the Read-only flag of <paramref name="filePath"/>, then opens the file for reading and
    /// writing and closes it at once. Says why a write would be refused, if it would. Never throws,
    /// and changes nothing in the file.
    /// </summary>
    DatFileWriteCheck CheckFile(string filePath);
}

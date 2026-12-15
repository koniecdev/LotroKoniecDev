using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// The game file, the one set aside next to it, and the two markers of a clean start (spec 0022). Every
/// change in the game folder is a rename or a delete, never a copy: the file holds 2 GB.
/// </summary>
public sealed class CleanStartFiles : ICleanStartFiles
{
    private const string RequestedMarkName = "clean-start-requested";

    private const string CleanMarkName = "clean-game-file";

    /// <remarks>
    /// The path comes from <c>config.json</c>, which any program of the player can change, so a path Windows
    /// cannot read counts as a folder that holds nothing.
    /// </remarks>
    public CleanStartFileState Inspect(string datFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datFilePath);

        try
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(datFilePath)) ?? string.Empty;
            FileInfo gameFile = new(datFilePath);
            FileInfo setAside = new(SetAsidePath(datFilePath));
            return new CleanStartFileState(
                HasGameFile: gameFile.Exists,
                HasSetAside: setAside.Exists,
                HasLauncher: File.Exists(Path.Combine(folder, DatFileConstants.LauncherFileName)),
                GameFileLength: gameFile.Exists ? gameFile.Length : 0,
                GameFileRecordedLength: gameFile.Exists ? ReadRecordedLength(datFilePath) : null,
                SetAsideLength: setAside.Exists ? setAside.Length : 0,
                IsGameFileInUse: gameFile.Exists && IsHeldForWriting(datFilePath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return new CleanStartFileState(false, false, false, 0, null, 0, IsGameFileInUse: false);
        }
    }

    public Result SetAside(string datFilePath) => Move(datFilePath, SetAsidePath(datFilePath));

    public Result PutBack(string datFilePath) => Move(SetAsidePath(datFilePath), datFilePath);

    public Result DeleteSetAside(string datFilePath) => Delete(SetAsidePath(datFilePath));

    public Result DeleteGameFile(string datFilePath) => Delete(datFilePath);

    public CleanStartMarks ReadMarks(DesktopPatchFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return new CleanStartMarks(File.Exists(RequestedMarkPath(files)), File.Exists(CleanMarkPath(files)));
    }

    public Result RequestCleanStart(DesktopPatchFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return WriteMark(RequestedMarkPath(files));
    }

    public Result WithdrawCleanStart(DesktopPatchFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return Delete(RequestedMarkPath(files));
    }

    public Result ForgetCleanGameFile(DesktopPatchFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return Delete(CleanMarkPath(files));
    }

    /// <remarks>
    /// The clean mark comes last, so a reset cut short never marks a file whose old state is still there. The ledger goes
    /// right before it: a reset cut short keeps the ledger with the old file it describes, should that file go back.
    /// </remarks>
    public Result ResetPatchState(DesktopPatchFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);

        string[] stateFiles =
        [
            SubFileIterationSnapshotStore.SnapshotPath(files.WorkingTranslationFilePath),
            files.GameVersionFilePath,
            RequestedMarkPath(files),
            TranslationLedger.LedgerPath(files.WorkingTranslationFilePath)
        ];
        foreach (string stateFile in stateFiles)
        {
            Result deleted = Delete(stateFile);
            if (deleted.IsFailure)
            {
                return deleted;
            }
        }

        return WriteMark(CleanMarkPath(files));
    }

    public Result ForgetStoredHash(DesktopPatchFiles files)
    {
        ArgumentNullException.ThrowIfNull(files);

        return Delete(files.GameVersionFilePath);
    }

    private static string SetAsidePath(string datFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datFilePath);

        return Path.Combine(Path.GetDirectoryName(datFilePath) ?? string.Empty, DatFileConstants.SetAsideDatFileName);
    }

    private static string RequestedMarkPath(DesktopPatchFiles files) => MarkPath(files, RequestedMarkName);

    private static string CleanMarkPath(DesktopPatchFiles files) => MarkPath(files, CleanMarkName);

    private static string MarkPath(DesktopPatchFiles files, string name) =>
        Path.Combine(Path.GetDirectoryName(files.WorkingTranslationFilePath) ?? string.Empty, name);

    /// <summary>
    /// Reads only the start of the file, never through <c>datexport.dll</c>. The share mode lets the read pass a launcher
    /// that writes the file. A file it cannot read records no length.
    /// </summary>
    private static long? ReadRecordedLength(string datFilePath)
    {
        try
        {
            using FileStream stream = new(datFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> fileStart = stackalloc byte[DatFileHeader.BytesNeeded];
            int read = stream.ReadAtLeast(fileStart, fileStart.Length, throwOnEndOfStream: false);
            return DatFileHeader.ReadRecordedFileLength(fileStart[..read]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Any I/O failure of a read open, such as a sharing violation, counts as a writer. A file the rights do not let
    /// the player read is no writer: the settle then finds no DAT header in it.
    /// </summary>
    private static bool IsHeldForWriting(string datFilePath)
    {
        try
        {
            using (new FileStream(datFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
            }

            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static Result Move(string from, string to)
    {
        try
        {
            File.Move(from, to, overwrite: false);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure(Failure(from, ex));
        }
    }

    /// <summary>A missing file, or a game that has no folder of its own yet, is already deleted.</summary>
    private static Result Delete(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return Result.Success();
            }

            if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            }

            File.Delete(path);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure(Failure(path, ex));
        }
    }

    private static Result WriteMark(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? string.Empty);
            File.WriteAllText(path, string.Empty);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure(Failure(path, ex));
        }
    }

    private static Error Failure(string path, Exception exception) =>
        exception is UnauthorizedAccessException
            ? DomainErrors.CleanStart.AccessDenied(path, exception.Message)
            : DomainErrors.CleanStart.FileSystemError(path, exception.Message);
}

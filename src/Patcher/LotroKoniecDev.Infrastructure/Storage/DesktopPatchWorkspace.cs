using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// The desktop app's translation files and patch state (#42). The download is shared, and each game
/// file gets its own folder under <c>games</c>, named by a hash of its full path. The ledger of one
/// install would otherwise judge another: rows holding our older Polish there match neither its
/// English digest nor the ledger, and stay skipped as "source moved" (ADR-0047 §4).
/// </summary>
public sealed class DesktopPatchWorkspace : IDesktopPatchWorkspace
{
    private const string TranslationFileName = "polish.txt";

    private const string DownloadFolderName = "download";

    private const string GamesFolderName = "games";

    private const string GameVersionFileName = "last_known_game_version.txt";

    /// <summary>16 hex characters: a collision between a player's few game folders is out of reach.</summary>
    private const int GameFolderKeyBytes = 8;

    private const int CopyBufferSize = 81920;

    private readonly string _gamesFolder;

    public string DownloadedTranslationFilePath { get; }

    public DesktopPatchFiles FilesFor(string datFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datFilePath);

        string gameFolder = Path.Combine(_gamesFolder, GameFolderKey(datFilePath));
        return new DesktopPatchFiles(
            Path.Combine(gameFolder, TranslationFileName),
            Path.Combine(gameFolder, GameVersionFileName));
    }

    /// <remarks>
    /// The bytes are copied through streams, so the copy never takes the source's attributes: a
    /// read-only source made through <c>File.Copy</c> would leave a read-only working copy that every
    /// later run fails to replace. The source is shared for reading and writing, as <c>File.Copy</c>
    /// shares it, so a file another program holds open is still read.
    /// </remarks>
    public Result UseTranslationFile(string sourcePath, DesktopPatchFiles files)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(files);

        FileStream source;
        try
        {
            source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unplugged drive, a missing folder and a network share that does not answer each fail
            // with their own error, and each means the same to the player: the file is gone.
            return Result.Failure(SourceFailure(sourcePath, ex));
        }

        string workingCopy = files.WorkingTranslationFilePath;
        string gameFolder = Path.GetDirectoryName(workingCopy)!;
        string tempPath = Path.Combine(gameFolder, $"{Guid.NewGuid():N}.tmp");
        Result copied;
        using (source)
        {
            try
            {
                Directory.CreateDirectory(gameFolder);
                copied = CopyToNewFile(source, sourcePath, tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                copied = Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError(tempPath, ex.Message));
            }
        }

        if (copied.IsFailure)
        {
            DeleteQuietly(tempPath);
            return copied;
        }

        try
        {
            ClearReadOnly(workingCopy);
            File.Move(tempPath, workingCopy, overwrite: true);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteQuietly(tempPath);
            return Result.Failure(DomainErrors.DesktopPatchWorkspace.FileSystemError(workingCopy, ex.Message));
        }
    }

    /// <param name="dataFolder">The app's own folder, which only administrators can change.</param>
    public DesktopPatchWorkspace(string dataFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);

        string fullDataFolder = Path.GetFullPath(dataFolder);
        _gamesFolder = Path.Combine(fullDataFolder, GamesFolderName);
        DownloadedTranslationFilePath = Path.Combine(fullDataFolder, DownloadFolderName, TranslationFileName);
    }

    /// <summary>
    /// Windows paths ignore letter case, so the key does too: a second folder for the same install
    /// would start a second ledger, and our older Polish there would stay skipped.
    /// </summary>
    private static string GameFolderKey(string datFilePath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(datFilePath).ToUpperInvariant()));
        return Convert.ToHexStringLower(hash, 0, GameFolderKeyBytes);
    }

    /// <summary>
    /// A read that fails after the open (a range another program locked, a drive lost during the copy)
    /// is the player's file again, not the data folder, so it gets the same answer as a failed open.
    /// A failed write throws and is the data folder's error.
    /// </summary>
    private static Result CopyToNewFile(FileStream source, string sourcePath, string targetPath)
    {
        using FileStream target = new(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[CopyBufferSize];
        while (true)
        {
            int read;
            try
            {
                read = source.Read(buffer, 0, buffer.Length);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Result.Failure(SourceFailure(sourcePath, ex));
            }

            if (read == 0)
            {
                return Result.Success();
            }

            target.Write(buffer, 0, read);
        }
    }

    private static Error SourceFailure(string sourcePath, Exception exception) =>
        File.Exists(sourcePath)
            ? DomainErrors.DesktopPatchWorkspace.SourceUnreadable(sourcePath, exception.Message)
            : DomainErrors.DesktopPatchWorkspace.SourceNotFound(sourcePath);

    /// <summary>An administrator may have set the flag by hand; it would stop every later replace.</summary>
    private static void ClearReadOnly(string path)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temp file with a random name harms nothing; it stays.
        }
    }
}

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// Stores the downloaded translation file and two small files next to it: <c>.etag</c> for the
/// conditional request and <c>.endpoint</c> for the last download URL that worked (#611). The launch
/// sync can then check for changes cheaply, and still find the file when discovery is unreachable.
/// </summary>
/// <remarks>
/// The player can close the desktop app during a download, so the app may end in the middle of a save. The
/// file and its <c>.etag</c> are therefore each replaced in one step (#1381, #1383). The <c>.etag</c> goes last:
/// a new file with the old one next to it is only downloaded again.
/// </remarks>
public sealed class TranslationFileCache : ITranslationFileCache
{
    private const string TempSuffix = ".tmp";

    public string? ReadETag(string translationFilePath) => ReadSidecar(ETagPath(translationFilePath));

    public string? ReadEndpointHref(string translationFilePath) => ReadSidecar(EndpointPath(translationFilePath));

    public Result Save(string translationFilePath, string content, string eTag)
    {
        try
        {
            EnsureDirectoryExists(translationFilePath);

            Replace(translationFilePath, content);
            Replace(ETagPath(translationFilePath), eTag);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure(DomainErrors.TranslationFileSync.CacheWriteError(translationFilePath, ex.Message));
        }
    }

    public Result SaveEndpointHref(string translationFilePath, string endpointHref)
    {
        try
        {
            EnsureDirectoryExists(translationFilePath);
            File.WriteAllText(EndpointPath(translationFilePath), endpointHref);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure(DomainErrors.TranslationFileSync.CacheWriteError(translationFilePath, ex.Message));
        }
    }

    /// <summary>
    /// Windows refuses the move while another program has the file open, even only for reading. A write in place
    /// still works when that program allows it, so a backup or a virus scanner does not stop „Graj”.
    /// </summary>
    private static void Replace(string path, string content)
    {
        string tempPath = path + TempSuffix;
        try
        {
            File.WriteAllText(tempPath, content);
            if (!TryMove(tempPath, path))
            {
                File.WriteAllText(path, content);
            }
        }
        finally
        {
            DeleteQuietly(tempPath);
        }
    }

    private static bool TryMove(string tempPath, string path)
    {
        try
        {
            File.Move(tempPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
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
            // The next save writes over a temp file that stays.
        }
    }

    private static string? ReadSidecar(string sidecarPath)
    {
        if (!File.Exists(sidecarPath))
        {
            return null;
        }

        try
        {
            return File.ReadAllText(sidecarPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable file means "nothing cached": the sync does a full download, or resolves
            // the endpoint from discovery only. A file written by an elevated run raises
            // UnauthorizedAccessException for a normal one, and that must not stop the launch.
            return null;
        }
    }

    private static void EnsureDirectoryExists(string translationFilePath)
    {
        string? directory = Path.GetDirectoryName(translationFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static string ETagPath(string translationFilePath) => translationFilePath + ".etag";

    private static string EndpointPath(string translationFilePath) => translationFilePath + ".endpoint";
}

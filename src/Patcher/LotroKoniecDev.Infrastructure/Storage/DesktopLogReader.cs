using System.Text;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// Reads the log the running app holds open, so every open shares it for writing. On Windows any other open
/// fails.
/// </summary>
public sealed class DesktopLogReader : IDesktopLogReader
{
    private readonly string _path;

    public string LogFolder { get; }

    /// <remarks>The length comes from the open file: the folder's own entry can lag behind a file still being written.</remarks>
    public long ReadLength()
    {
        try
        {
            using FileStream log = Open();
            return log.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    public string ReadTail(long length)
    {
        try
        {
            using FileStream log = Open();
            if (length <= 0 || log.Length < length)
            {
                return string.Empty;
            }

            int count = (int)Math.Min(length, DesktopLogTail.MaxBytes);
            log.Seek(length - count, SeekOrigin.Begin);
            byte[] bytes = new byte[count];
            log.ReadExactly(bytes);

            // A cut falls inside a line, and that line is left out: see DesktopLogTail.Fit.
            int start = count < length ? Array.IndexOf(bytes, (byte)'\n') + 1 : 0;
            return start == 0 && count < length
                ? string.Empty
                : DesktopLogTail.Fit(Encoding.UTF8.GetString(bytes, start, count - start));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    public DesktopLogReader(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _path = Path.GetFullPath(path);
        LogFolder = Path.GetDirectoryName(_path)!;
    }

    private FileStream Open() => new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}

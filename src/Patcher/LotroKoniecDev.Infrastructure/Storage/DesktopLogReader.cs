using System.Text;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// Reads a log while another program may still write it: the running app holds its own log open, and the installer
/// that restarted the app can still hold its log (#1723). So every open shares the file for writing. On Windows any
/// other open fails.
/// </summary>
public sealed class DesktopLogReader : IDesktopLogReader
{
    private readonly string _path;
    private readonly int _maxLines;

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
            int start = count < length ? Array.IndexOf(bytes, (byte)'\n') + 1 : PreambleLength(bytes);
            return start == 0 && count < length
                ? string.Empty
                : DesktopLogTail.Fit(Encoding.UTF8.GetString(bytes, start, count - start), _maxLines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    public DesktopLogReader(string path)
        : this(path, DesktopLogTail.MaxLines)
    {
    }

    /// <param name="maxLines">How many of the last lines a read keeps, within <see cref="DesktopLogTail.MaxBytes"/>.</param>
    public DesktopLogReader(string path, int maxLines)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLines);

        _path = Path.GetFullPath(path);
        _maxLines = maxLines;
        LogFolder = Path.GetDirectoryName(_path)!;
    }

    /// <summary>Inno Setup starts its log with the UTF-8 mark, which would show as a stray character in the preview.</summary>
    private static int PreambleLength(byte[] bytes) =>
        bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;

    private FileStream Open() => new(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}

using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// Moves the desktop app's log aside at a start when it is too long, so the app begins a new one under the same
/// name (#1716). Serilog's own rolling would write to a new name, and the error report, the app's texts and the
/// privacy policy use the fixed one.
/// </summary>
/// <remarks>
/// A crash marker holds the length of the log at the crash (spec 0020), so the log stays while a marker waits. A
/// marker that nobody can delete therefore keeps the log from ever being moved on that PC. Serilog stops writing at
/// 1 GB, so a log of that size that stays takes no line, not even the one that says why it stayed.
/// </remarks>
public sealed class DesktopLogMover
{
    public const long MaxLength = 10 * 1024 * 1024;

    private readonly string _logFilePath;
    private readonly string _crashMarkerPath;

    public string OldLogPath { get; }

    /// <summary>Call it before the log is opened: Windows does not move a file that a logger holds.</summary>
    /// <returns>Whether the log was moved. A move that failed leaves the log as it was, and the next start tries again.</returns>
    public Result<bool> MoveWhenFull()
    {
        try
        {
            FileInfo log = new(_logFilePath);
            if (!log.Exists || log.Length <= MaxLength || File.Exists(_crashMarkerPath))
            {
                return Result.Success(false);
            }

            File.Move(_logFilePath, OldLogPath, overwrite: true);
            return Result.Success(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<bool>(DomainErrors.DesktopLog.NotMoved(_logFilePath, ex.Message));
        }
    }

    public DesktopLogMover(string logFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logFilePath);

        _logFilePath = Path.GetFullPath(logFilePath);
        _crashMarkerPath = Path.Combine(Path.GetDirectoryName(_logFilePath)!, CrashReportStore.FileName);
        OldLogPath = Path.ChangeExtension(_logFilePath, ".old.log");
    }
}

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.AppUpdating;

/// <summary>
/// The update's download folders, the installer's log and the update record (spec 0016). The desktop
/// app keeps them all in <see cref="FolderName"/> next to its exe: the log, the record and the
/// installer's marker in the folder itself, so the clean-up of old download folders never removes them.
/// </summary>
public sealed class AppUpdateWorkspace : IAppUpdateWorkspace
{
    public const string FolderName = "updates";

    /// <summary>The release smoke test writes a record under this name too.</summary>
    public const string RecordFileName = "update-record.json";

    /// <summary>The installer writes and deletes it under the same name (<c>installer/LotroPoPolsku.iss</c>).</summary>
    public const string UnfinishedInstallMarkerName = "install-unfinished.marker";

    /// <summary>With <see cref="OldLogRetryPause"/>, about five seconds: an antivirus holds a file only for a moment.</summary>
    private const int OldLogTries = 10;

    private static readonly TimeSpan OldLogRetryPause = TimeSpan.FromMilliseconds(500);

    private static readonly JsonSerializerOptions RecordJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _downloadsRoot;
    private readonly string _logFolder;
    private readonly string _recordPath;
    private readonly string _unfinishedInstallMarkerPath;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _oldLogRetryPause;

    public void CleanUpOldDownloads()
    {
        try
        {
            if (!Directory.Exists(_downloadsRoot))
            {
                return;
            }

            foreach (string folder in Directory.EnumerateDirectories(_downloadsRoot))
            {
                TryDelete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the next start tries again.
        }
    }

    public Result<string> CreateDownloadFolder()
    {
        string folder = Path.Combine(_downloadsRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            return Result.Success(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<string>(DomainErrors.AppUpdate.FileSystemError(folder, ex.Message));
        }
    }

    public void DeleteDownloadFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        TryDelete(folder);
    }

    public async Task<Result<string>> PrepareInstallerLogPathAsync(CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(_logFolder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<string>(DomainErrors.AppUpdate.FileSystemError(_logFolder, ex.Message));
        }

        string logPath = Path.Combine(_logFolder, DesktopReleasePolicy.InstallerLogFileName);
        for (int attempt = 1; ; attempt++)
        {
            string? problem = TryRemoveOldLog(logPath);
            if (problem is null)
            {
                return Result.Success(logPath);
            }

            if (attempt == OldLogTries)
            {
                return Result.Failure<string>(DomainErrors.AppUpdate.FileSystemError(logPath, problem));
            }

            await Task.Delay(_oldLogRetryPause, _timeProvider, cancellationToken);
        }
    }

    public Result WriteUpdateRecord(AppUpdateRecordKind kind, string version)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(kind, AppUpdateRecordKind.Unreadable);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        string json = JsonSerializer.Serialize(
            new RecordFile(kind.ToString(), version, _timeProvider.GetUtcNow()), RecordJsonOptions);
        try
        {
            Directory.CreateDirectory(_downloadsRoot);
            File.WriteAllText(_recordPath, json);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure(DomainErrors.AppUpdate.FileSystemError(_recordPath, ex.Message));
        }
    }

    public TakenUpdateRecord? TakeUpdateRecord()
    {
        string? json;
        try
        {
            if (!File.Exists(_recordPath))
            {
                return null;
            }

            json = File.ReadAllText(_recordPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            json = null;
        }

        bool deleted = TryDeleteRecord();
        return json is not null && TryParseRecord(json, out AppUpdateRecordKind kind, out string? version, out DateTimeOffset writtenAt)
            ? new TakenUpdateRecord(kind, version, _timeProvider.GetUtcNow() - writtenAt, deleted)
            : new TakenUpdateRecord(AppUpdateRecordKind.Unreadable, string.Empty, TimeSpan.Zero, deleted);
    }

    public void DeleteUpdateRecord() => TryDeleteRecord();

    public bool HasUnfinishedInstall() => File.Exists(_unfinishedInstallMarkerPath);

    /// <param name="downloadsRoot">The folder that holds one sub-folder per update, and the update record.</param>
    /// <param name="logFolder">The folder the installer writes its log to.</param>
    public AppUpdateWorkspace(string downloadsRoot, string logFolder)
        : this(downloadsRoot, logFolder, TimeProvider.System)
    {
    }

    /// <summary>
    /// Tests pass a clock, so a record's age is known, and the pause between the tries to delete an old log
    /// runs on it.
    /// </summary>
    internal AppUpdateWorkspace(string downloadsRoot, string logFolder, TimeProvider timeProvider)
        : this(downloadsRoot, logFolder, timeProvider, OldLogRetryPause)
    {
    }

    /// <summary>
    /// Tests also pass their own pause: none, so a held log fails at once, or a short one that their fake clock
    /// ends.
    /// </summary>
    internal AppUpdateWorkspace(string downloadsRoot, string logFolder, TimeProvider timeProvider, TimeSpan oldLogRetryPause)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadsRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(logFolder);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _downloadsRoot = Path.GetFullPath(downloadsRoot);
        _logFolder = Path.GetFullPath(logFolder);
        _recordPath = Path.Combine(_downloadsRoot, RecordFileName);
        _unfinishedInstallMarkerPath = Path.Combine(_downloadsRoot, UnfinishedInstallMarkerName);
        _timeProvider = timeProvider;
        _oldLogRetryPause = oldLogRetryPause;
    }

    /// <summary>
    /// A log of an earlier attempt must never pass as this attempt's log in a report (#1723). Inno Setup overwrites it,
    /// but a Setup that fails before it opens its log would leave it. A log another program holds open can still be
    /// emptied when that program shares it for writing.
    /// </summary>
    /// <returns><c>null</c> when no old log is left, or why it is still there.</returns>
    private static string? TryRemoveOldLog(string logPath)
    {
        try
        {
            File.Delete(logPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It may still be emptied below.
        }

        try
        {
            using FileStream log = new(logPath, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return null;
        }
        catch (FileNotFoundException)
        {
            // Deleted, or there was none.
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Only the names <see cref="AppUpdateRecordKind"/> writes are read, never a number, so an edited
    /// file cannot pass as another kind.
    /// </summary>
    private static bool TryParseRecord(
        string json,
        out AppUpdateRecordKind kind,
        [NotNullWhen(true)] out string? version,
        out DateTimeOffset writtenAt)
    {
        kind = AppUpdateRecordKind.Unreadable;
        version = null;
        writtenAt = default;
        try
        {
            if (JsonSerializer.Deserialize<RecordFile>(json, RecordJsonOptions) is not
                {
                    Kind: { } kindName,
                    Version: { Length: > 0 } recordVersion,
                    WrittenAt: { } recordTime
                }
                || kindName == nameof(AppUpdateRecordKind.Unreadable)
                || !Enum.GetNames<AppUpdateRecordKind>().Contains(kindName, StringComparer.Ordinal))
            {
                return false;
            }

            kind = Enum.Parse<AppUpdateRecordKind>(kindName);
            version = recordVersion;
            writtenAt = recordTime;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private bool TryDeleteRecord()
    {
        try
        {
            File.Delete(_recordPath);
            return !File.Exists(_recordPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// A folder whose installer is still running (the new version starts before the old installer has
    /// ended) is locked and stays for the next start.
    /// </summary>
    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next start.
        }
    }

    private sealed record RecordFile(string? Kind, string? Version, DateTimeOffset? WrittenAt);
}

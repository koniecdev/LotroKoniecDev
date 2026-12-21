namespace LotroKoniecDev.Application.Abstractions;

/// <summary>The folders the desktop app's update writes to (spec 0016).</summary>
public interface IAppUpdateWorkspace
{
    /// <summary>
    /// Deletes the folders earlier updates left behind. Best effort: a folder in use stays for the
    /// next start, and nothing here ever fails the check.
    /// </summary>
    void CleanUpOldDownloads();

    /// <summary>A new, empty folder for one update's downloads.</summary>
    Result<string> CreateDownloadFolder();

    /// <summary>
    /// Deletes one update's folder after the update failed. Best effort, like
    /// <see cref="CleanUpOldDownloads"/>: a folder that cannot go now goes at the next start.
    /// </summary>
    void DeleteDownloadFolder(string folder);

    /// <summary>
    /// The absolute path of the installer's log file, with its folder created (Inno Setup stops when it
    /// cannot create the log) and the log of an earlier attempt deleted or emptied, so a report of a failed
    /// update never sends it (#1723). A log that stays held fails with a disk error.
    /// </summary>
    Task<Result<string>> PrepareInstallerLogPathAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Writes the one record the next start reads (spec 0016, "The update record"): what the app tried,
    /// for which version, and when. A new record replaces the old one.
    /// </summary>
    Result WriteUpdateRecord(AppUpdateRecordKind kind, string version);

    /// <summary>Reads the record and deletes it, so it acts at most once. <c>null</c> when there is none.</summary>
    TakenUpdateRecord? TakeUpdateRecord();

    /// <summary>
    /// Deletes the record after an installer that did not start, or that stopped while the app still ran,
    /// so the next start does not take it for a finished install. Best effort.
    /// </summary>
    void DeleteUpdateRecord();

    /// <summary>
    /// Whether the installer left its marker of a failed install that could not put every file back
    /// (spec 0016, "An install that fails"). Only a successful install deletes it, never the app.
    /// </summary>
    bool HasUnfinishedInstall();
}

public enum AppUpdateRecordKind
{
    /// <summary>The file holds nothing this app can read. It is deleted like any other record.</summary>
    Unreadable,

    /// <summary>Written just before the app starts the installer.</summary>
    InstallStarted,

    /// <summary>Written when a download of the release's files failed or ran out of time.</summary>
    DownloadFailed
}

/// <param name="Age">How long ago the record was written. It is negative when the clock moved back since.</param>
/// <param name="Deleted">Whether the file is gone now. A record that stays would be read again.</param>
public sealed record TakenUpdateRecord(AppUpdateRecordKind Kind, string Version, TimeSpan Age, bool Deleted);

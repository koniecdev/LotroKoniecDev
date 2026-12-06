namespace LotroKoniecDev.Application.Abstractions;

/// <summary>
/// The files the desktop app's Patch and Play keep under the exe's <c>data</c> folder, which only
/// administrators can change once the app is installed (ADR-0069 amendment of 2026-11-18, item 2).
/// The patcher writes its small files next to the translation file it reads, so every patch reads a
/// working copy the app makes, and never the player's own file. Each game file has its own working
/// copy and version file, so the ledger and the stored hash of one install never judge another.
/// </summary>
public interface IDesktopPatchWorkspace
{
    /// <summary>Where the download from the server goes, with its <c>.etag</c> and <c>.endpoint</c>.</summary>
    string DownloadedTranslationFilePath { get; }

    /// <summary>The same game file always gets the same folder, whatever the letter case of its path.</summary>
    DesktopPatchFiles FilesFor(string datFilePath);

    /// <summary>
    /// Copies the file over the game file's working copy. A missing file gives
    /// <c>DesktopPatchWorkspace.NotFound</c> and leaves the working copy as it was.
    /// </summary>
    Result UseTranslationFile(string sourcePath, DesktopPatchFiles files);
}

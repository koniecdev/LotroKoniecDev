namespace LotroKoniecDev.Application.Abstractions;

/// <summary>
/// The files of the desktop app's clean start (spec 0022): the game file and the one set aside next to it,
/// and the markers in the game's own folder of the patch state. The game folder's methods take the game
/// file's path, even when only the file set aside exists; the markers' methods take the game's patch files.
/// </summary>
public interface ICleanStartFiles
{
    /// <summary>
    /// Reads what the game folder holds now. Never throws: a path it cannot use counts as a folder that holds nothing,
    /// and a game file it cannot read records no length.
    /// </summary>
    CleanStartFileState Inspect(string datFilePath);

    /// <summary>Renames the game file to the name set aside. Never overwrites a file already set aside.</summary>
    Result SetAside(string datFilePath);

    /// <summary>Renames the file set aside back to the game file. Never overwrites a game file.</summary>
    Result PutBack(string datFilePath);

    Result DeleteSetAside(string datFilePath);

    Result DeleteGameFile(string datFilePath);

    CleanStartMarks ReadMarks(DesktopPatchFiles files);

    Result RequestCleanStart(DesktopPatchFiles files);

    /// <summary>Drops a request of „Napraw teksty”. A request that is not there is already dropped.</summary>
    Result WithdrawCleanStart(DesktopPatchFiles files);

    /// <summary>The game file is about to get our Polish, so it no longer counts as the clean one.</summary>
    Result ForgetCleanGameFile(DesktopPatchFiles files);

    /// <summary>
    /// Deletes the ledger, the iteration snapshot and the game version file with its stored hash, so the next
    /// patch starts from zero, and drops the request. Then marks the game file as the clean one.
    /// </summary>
    Result ResetPatchState(DesktopPatchFiles files);

    /// <summary>
    /// Deletes the game version file with the hash of the last translation file that was applied, so the next patch
    /// runs whatever the translation file holds. The uninstall does it before it deletes the game file.
    /// </summary>
    Result ForgetStoredHash(DesktopPatchFiles files);
}

/// <param name="HasLauncher">The launcher sits in the game folder, so the folder is a game's.</param>
/// <param name="GameFileRecordedLength">
/// The file size the game file's DAT header records, or <c>null</c> when the header cannot be read or is no DAT header.
/// </param>
/// <param name="IsGameFileInUse">Another program holds the game file open for writing.</param>
public sealed record CleanStartFileState(
    bool HasGameFile,
    bool HasSetAside,
    bool HasLauncher,
    long GameFileLength,
    long? GameFileRecordedLength,
    long SetAsideLength,
    bool IsGameFileInUse);

/// <param name="IsRequested">„Napraw teksty” asked for a clean start of this game.</param>
/// <param name="IsClean">The game file is the launcher's clean one, and no patch has touched it since.</param>
public sealed record CleanStartMarks(bool IsRequested, bool IsClean);

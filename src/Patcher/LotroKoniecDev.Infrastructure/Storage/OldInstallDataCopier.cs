using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// Brings the settings and the patch state of an install under Program Files (0.2.x and older) into the
/// player's own install (#1707). Without the ledger, rows that hold our older Polish would be skipped as
/// "source moved" (ADR-0047 §4). The app copies them itself, because the installer that moves an old install
/// runs with admin rights and must not write into a folder the player controls.
/// </summary>
/// <remarks>
/// Runs at every start and copies only what is missing, so a copy that failed is tried again. The old folder
/// stays, as after an uninstall: only an administrator can remove it.
/// </remarks>
public sealed class OldInstallDataCopier
{
    private const string GamesFolderName = "games";

    private const string SettingsFileName = "config.json";

    private const string UnfinishedSuffix = ".copying";

    private readonly string _oldDataFolder;
    private readonly string _dataFolder;

    /// <returns>How many things were copied. One that fails does not stop the others.</returns>
    public Result<int> CopyMissing()
    {
        string oldGamesFolder = Path.Combine(_oldDataFolder, GamesFolderName);
        string oldSettingsFile = Path.Combine(_oldDataFolder, SettingsFileName);
        List<string> failures = [];
        int copied = 0;

        foreach (string oldGameFolder in ListFolders(oldGamesFolder, failures))
        {
            copied += TryCopy(
                oldGameFolder,
                Path.Combine(_dataFolder, GamesFolderName, Path.GetFileName(oldGameFolder)),
                Directory.Exists,
                CopyFolder,
                failures);
        }

        if (File.Exists(oldSettingsFile))
        {
            copied += TryCopy(
                oldSettingsFile, Path.Combine(_dataFolder, SettingsFileName), File.Exists, CopySettings, failures);
        }

        return failures.Count == 0
            ? Result.Success(copied)
            : Result.Failure<int>(DomainErrors.OldInstallData.NotCopied(string.Join(" ", failures)));
    }

    /// <param name="oldDataFolder">The data folder of an install under Program Files.</param>
    /// <param name="dataFolder">The data folder of this install.</param>
    public OldInstallDataCopier(string oldDataFolder, string dataFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldDataFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);

        _oldDataFolder = Path.GetFullPath(oldDataFolder);
        _dataFolder = Path.GetFullPath(dataFolder);
    }

    private static string[] ListFolders(string folder, List<string> failures)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add($"'{folder}': {ex.Message}");
            return [];
        }
    }

    private static int TryCopy(
        string source, string target, Func<string, bool> exists, Action<string, string> copy, List<string> failures)
    {
        try
        {
            if (exists(target))
            {
                return 0;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            copy(source, target);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add($"'{source}': {ex.Message}");
            return 0;
        }
    }

    /// <summary>The last step is a rename, so a copy that was cut short never counts as a copied folder.</summary>
    private static void CopyFolder(string source, string target)
    {
        string unfinished = target + UnfinishedSuffix;
        if (Directory.Exists(unfinished))
        {
            Directory.Delete(unfinished, recursive: true);
        }

        Directory.CreateDirectory(unfinished);
        foreach (string file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(unfinished, Path.GetFileName(file)));
        }

        Directory.Move(unfinished, target);
    }

    private static void CopySettings(string source, string target)
    {
        string unfinished = target + UnfinishedSuffix;
        File.Copy(source, unfinished, overwrite: true);
        File.Move(unfinished, target);
    }
}

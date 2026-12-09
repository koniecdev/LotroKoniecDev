using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using Microsoft.Extensions.Logging;
using static LotroKoniecDev.Cli.ConsoleWriter;

namespace LotroKoniecDev.Cli;

internal sealed partial class BackupManager : IBackupManager
{
    private readonly ILogger<BackupManager> _logger;

    public Result Create(string datPath)
    {
        string backupPath = datPath + ".backup";

        try
        {
            if (File.Exists(backupPath))
            {
                WriteInfo($"Backup already exists: {backupPath}");
            }
            else
            {
                WriteInfo($"Creating backup: {backupPath}");
                File.Copy(datPath, backupPath);
            }

            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure(
                DomainErrors.Backup.CannotCreate(backupPath, ex.Message));
        }
    }

    public void Restore(string datPath)
    {
        string backupPath = datPath + ".backup";

        Console.WriteLine();
        WriteWarning("Restoring from backup...");

        try
        {
            if (!File.Exists(backupPath))
            {
                return;
            }

            File.Copy(backupPath, datPath, overwrite: true);
            WriteInfo("Restored from backup.");
        }
        catch (Exception ex)
        {
            // It runs only after a patch crashed, so the game file may be broken: the log needs the cause (#1672).
            LogRestoreFailed(_logger, backupPath, ex);
        }
    }

    public BackupManager(ILogger<BackupManager> logger)
    {
        _logger = logger;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to restore the backup {BackupPath}")]
    private static partial void LogRestoreFailed(ILogger logger, string backupPath, Exception exception);
}

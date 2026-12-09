using LotroKoniecDev.Cli;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// A restore runs only after a patch crashed, so a failed one is written to patcher.log with its cause
/// (#1672). The game file's place holds a folder, so the copy over it fails on every system.
/// </summary>
public sealed class BackupManagerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lotro-backup-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Restore_TheCopyFails_WritesAnErrorLineWithTheException()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        BackupManager manager = new(new Logger<BackupManager>(loggerFactory));
        string datPath = Path.Combine(_folder, "client_local_English.dat");
        Directory.CreateDirectory(datPath);
        File.WriteAllText(datPath + ".backup", "backup");

        // Act
        manager.Restore(datPath);

        // Assert
        CapturingLoggerFactory.LogEntry entry = loggerFactory.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Error);
        entry.Exception.ShouldNotBeNull();
    }

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
    }
}

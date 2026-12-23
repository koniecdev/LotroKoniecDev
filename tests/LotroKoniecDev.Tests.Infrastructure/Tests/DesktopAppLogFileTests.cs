using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.Infrastructure.Storage;
using Serilog.Core;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>The app's log as a start of the app opens it: a full one gets a new file under the same name (#1716).</summary>
public sealed class DesktopAppLogFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-app-log-tests-{Guid.NewGuid():N}");

    private string LogPath => Path.Combine(_folder, "LotroPoPolsku.log");

    private string OldLogPath => Path.Combine(_folder, "LotroPoPolsku.old.log");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void OpenLog_NoLogYet_WritesDebugLinesWithTheirDate()
    {
        // Act
        using (Logger logger = Program.OpenLog(LogPath))
        {
            logger.Debug("a detail for a bug report");
        }

        // Assert
        File.ReadAllLines(LogPath).ShouldHaveSingleItem()
            .ShouldMatch(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[DBG\] a detail for a bug report$");
    }

    [Fact]
    public void OpenLog_AShortLog_GoesOnInTheSameFile()
    {
        // Arrange
        File.WriteAllText(LogPath, "a line of an earlier start\n");

        // Act
        OpenAndWrite("the next line");

        // Assert
        string[] lines = File.ReadAllLines(LogPath);
        lines.Length.ShouldBe(2);
        lines[0].ShouldBe("a line of an earlier start");
        lines[1].ShouldEndWith("[INF] the next line");
        File.Exists(OldLogPath).ShouldBeFalse();
    }

    [Fact]
    public void OpenLog_AFullLog_StartsANewFileUnderTheSameName()
    {
        // Arrange
        WriteFullLog();

        // Act
        OpenAndWrite("the next line");

        // Assert
        string[] lines = File.ReadAllLines(LogPath);
        lines.Length.ShouldBe(2);
        lines[0].ShouldEndWith("[INF] The log was full, so its older lines are in LotroPoPolsku.old.log");
        lines[1].ShouldEndWith("[INF] the next line");
        File.ReadLines(OldLogPath).First().ShouldBe("a line of an earlier start");
    }

    [Fact]
    public void OpenLog_AFullLogAnotherProgramReads_GoesOnInItAndSaysWhy()
    {
        // Arrange: such as an editor in which the player opened the log.
        WriteFullLog();
        using FileStream reader = new(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        // Act
        OpenAndWrite("the next line");

        // Assert
        string[] lastLines = File.ReadLines(LogPath).TakeLast(2).ToArray();
        lastLines[0].ShouldContain($"[WRN] The log '{LogPath}' is full but was not moved aside");
        lastLines[1].ShouldEndWith("[INF] the next line");
        File.Exists(OldLogPath).ShouldBeFalse();
    }

    public DesktopAppLogFileTests()
    {
        Directory.CreateDirectory(_folder);
    }

    private void OpenAndWrite(string line)
    {
        using Logger logger = Program.OpenLog(LogPath);
        logger.Information("{Line:l}", line);
    }

    private void WriteFullLog()
    {
        using StreamWriter log = File.CreateText(LogPath);
        log.Write("a line of an earlier start\n");
        log.Write(new string('x', (int)DesktopLogMover.MaxLength));
        log.Write('\n');
    }
}

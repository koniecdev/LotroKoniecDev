using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>The desktop app's log when it is too long at a start, against the real filesystem (#1716).</summary>
public sealed class DesktopLogMoverTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-log-mover-tests-{Guid.NewGuid():N}");
    private readonly DesktopLogMover _sut;

    private string LogPath => Path.Combine(_folder, "LotroPoPolsku.log");

    private string OldLogPath => Path.Combine(_folder, "LotroPoPolsku.old.log");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void MoveWhenFull_NoLogYet_MovesNothing()
    {
        // Act
        Result<bool> moved = _sut.MoveWhenFull();

        // Assert
        moved.Value.ShouldBeFalse();
        Directory.EnumerateFileSystemEntries(_folder).ShouldBeEmpty();
    }

    [Fact]
    public void MoveWhenFull_ALogAtTheLimit_StaysWhereItIs()
    {
        // Arrange
        WriteFile(LogPath, DesktopLogMover.MaxLength);

        // Act
        Result<bool> moved = _sut.MoveWhenFull();

        // Assert
        moved.Value.ShouldBeFalse();
        new FileInfo(LogPath).Length.ShouldBe(DesktopLogMover.MaxLength);
        File.Exists(OldLogPath).ShouldBeFalse();
    }

    [Fact]
    public void MoveWhenFull_ALogOverTheLimit_BecomesTheOlderLog()
    {
        // Arrange
        WriteFile(LogPath, DesktopLogMover.MaxLength + 1);

        // Act
        Result<bool> moved = _sut.MoveWhenFull();

        // Assert
        moved.Value.ShouldBeTrue();
        File.Exists(LogPath).ShouldBeFalse();
        _sut.OldLogPath.ShouldBe(OldLogPath);
        new FileInfo(OldLogPath).Length.ShouldBe(DesktopLogMover.MaxLength + 1);
    }

    [Theory]
    [InlineData(10 * 1024 * 1024, false)]
    [InlineData(10 * 1024 * 1024 + 1, true)]
    public void MoveWhenFull_ALogAroundTenMegabytes_MovesOnlyALongerOne(long length, bool expected)
    {
        // Arrange
        WriteFile(LogPath, length);

        // Act
        Result<bool> moved = _sut.MoveWhenFull();

        // Assert
        moved.Value.ShouldBe(expected);
        File.Exists(OldLogPath).ShouldBe(expected);
    }

    [Fact]
    public void MoveWhenFull_AnOlderLogFromBefore_IsReplaced()
    {
        // Arrange
        WriteFile(LogPath, DesktopLogMover.MaxLength + 1);
        File.WriteAllText(OldLogPath, "lines of the move before");

        // Act
        Result<bool> moved = _sut.MoveWhenFull();

        // Assert
        moved.Value.ShouldBeTrue();
        File.Exists(LogPath).ShouldBeFalse();
        new FileInfo(OldLogPath).Length.ShouldBe(DesktopLogMover.MaxLength + 1);
    }

    [Fact]
    public void MoveWhenFull_ACrashReportWaits_LeavesTheLogForIt()
    {
        // Arrange: the marker holds the length of this log, so the report reads its lines from here.
        WriteFile(LogPath, DesktopLogMover.MaxLength + 1);
        File.WriteAllText(Path.Combine(_folder, "crash-report.json"), "{}");

        // Act
        Result<bool> moved = _sut.MoveWhenFull();

        // Assert
        moved.Value.ShouldBeFalse();
        new FileInfo(LogPath).Length.ShouldBe(DesktopLogMover.MaxLength + 1);
        File.Exists(OldLogPath).ShouldBeFalse();
    }

    [Fact]
    public void MoveWhenFull_AFolderStandsWhereTheOlderLogGoes_FailsAndLeavesTheLog()
    {
        // Arrange
        WriteFile(LogPath, DesktopLogMover.MaxLength + 1);
        Directory.CreateDirectory(OldLogPath);

        // Act
        Result<bool> moved = _sut.MoveWhenFull();

        // Assert
        moved.Error.Code.ShouldBe(DomainErrors.DesktopLog.NotMovedCode);
        moved.Error.Message.ShouldContain(LogPath);
        new FileInfo(LogPath).Length.ShouldBe(DesktopLogMover.MaxLength + 1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_NoLogPath_Throws(string? logFilePath)
    {
        // The parameter name matters: on Windows, Path.GetFullPath refuses a blank path too, under its own name.
        Should.Throw<ArgumentException>(() => new DesktopLogMover(logFilePath!)).ParamName.ShouldBe("logFilePath");
    }

    public DesktopLogMoverTests()
    {
        Directory.CreateDirectory(_folder);
        _sut = new DesktopLogMover(LogPath);
    }

    private static void WriteFile(string path, long length)
    {
        using FileStream file = File.Create(path);
        file.SetLength(length);
    }
}

using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>Only Windows refuses to move a file that another program holds open.</summary>
public sealed class DesktopLogMoverTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-log-in-use-tests-{Guid.NewGuid():N}");

    private string LogPath => Path.Combine(_folder, "LotroPoPolsku.log");

    private string OldLogPath => Path.Combine(_folder, "LotroPoPolsku.old.log");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("LotroPoPolsku.log")]
    [InlineData("LotroPoPolsku.old.log")]
    public void MoveWhenFull_AnotherProgramHoldsOneOfTheFiles_FailsAndLosesNoLine(string heldFile)
    {
        // Arrange
        using FileStream held = new(Path.Combine(_folder, heldFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        DesktopLogMover sut = new(LogPath);

        // Act
        Result<bool> moved = sut.MoveWhenFull();

        // Assert
        moved.Error.Code.ShouldBe(DomainErrors.DesktopLog.NotMovedCode);
        new FileInfo(LogPath).Length.ShouldBe(DesktopLogMover.MaxLength + 1);
        File.ReadAllText(OldLogPath).ShouldBe("lines of the move before");
    }

    public DesktopLogMoverTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(OldLogPath, "lines of the move before");
        using FileStream log = File.Create(LogPath);
        log.SetLength(DesktopLogMover.MaxLength + 1);
    }
}

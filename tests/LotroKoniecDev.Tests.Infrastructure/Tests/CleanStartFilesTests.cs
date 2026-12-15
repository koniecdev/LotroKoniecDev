using System.Diagnostics;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The cases of the clean start's files that need Windows file semantics (spec 0022): a file another program
/// holds open, and a folder or file whose rights refuse the change, set with Windows' own <c>icacls</c>. The
/// "Windows refuses" answer decides which text the player reads. The other cases run on any OS in
/// <c>Infrastructure.Tests.Integration</c>.
/// </summary>
/// <remarks>The deny entries are for Everyone, so they hold in an elevated test run too.</remarks>
public sealed class CleanStartFilesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"lotro-clean-start-tests-{Guid.NewGuid():N}");

    private readonly CleanStartFiles _sut = new();

    private string DatFilePath => Path.Combine(_directory, DatFileConstants.DatFileName);

    private string SetAsidePath => Path.Combine(_directory, DatFileConstants.SetAsideDatFileName);

    public void Dispose()
    {
        Icacls($"\"{_directory}\" /remove:d *S-1-1-0");
        Icacls($"\"{DatFilePath}\" /remove:d *S-1-1-0");
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Inspect_AGameFileAWriterHolds_SaysItIsInUse()
    {
        // Arrange: the launcher writing the new file, as far as Windows shows it.
        WriteGameFile();
        using FileStream writer = new(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.IsGameFileInUse.ShouldBeTrue();
    }

    [Fact]
    public void Inspect_AGameFileHeldWithNoSharing_StillSeesBothFilesAndSaysItIsInUse()
    {
        // Arrange: the header read fails here, and the settle must still see the file set aside and wait.
        WriteGameFile();
        File.WriteAllText(SetAsidePath, "old game");
        using FileStream holder = new(DatFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.HasGameFile.ShouldBeTrue();
        state.HasSetAside.ShouldBeTrue();
        state.IsGameFileInUse.ShouldBeTrue();
        state.GameFileRecordedLength.ShouldBeNull();
    }

    [Fact]
    public void Inspect_AGameFileAReaderHolds_SaysItIsFree()
    {
        // Arrange
        WriteGameFile();
        using FileStream reader = new(DatFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.IsGameFileInUse.ShouldBeFalse();
    }

    [Fact]
    public void SetAside_AGameFileAnotherProgramHolds_FailsAndLeavesItWhereItIs()
    {
        // Arrange
        WriteGameFile();
        using FileStream holder = new(DatFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Act
        Result result = _sut.SetAside(DatFilePath);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        File.Exists(DatFilePath).ShouldBeTrue();
        File.Exists(Path.Combine(_directory, DatFileConstants.SetAsideDatFileName)).ShouldBeFalse();
    }

    [Fact]
    public void SetAside_InAFolderThatRefusesANewFile_SaysWindowsRefusesAndLeavesTheFile()
    {
        // Arrange: the "only the text file" grant of #1707 leaves the folder like this.
        WriteGameFile();
        Icacls($"\"{_directory}\" /deny *S-1-1-0:(WD,AD)");

        // Act
        Result result = _sut.SetAside(DatFilePath);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.AccessDeniedCode);
        File.Exists(DatFilePath).ShouldBeTrue();
        File.Exists(SetAsidePath).ShouldBeFalse();
    }

    [Fact]
    public void PutBack_InAFolderThatRefusesANewFile_SaysWindowsRefusesAndKeepsTheOldFile()
    {
        // Arrange
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SetAsidePath, "old game");
        Icacls($"\"{_directory}\" /deny *S-1-1-0:(WD,AD)");

        // Act
        Result result = _sut.PutBack(DatFilePath);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.AccessDeniedCode);
        File.Exists(SetAsidePath).ShouldBeTrue();
    }

    [Fact]
    public void DeleteSetAside_AFileAnotherProgramHolds_FailsAndKeepsIt()
    {
        // Arrange
        Directory.CreateDirectory(_directory);
        File.WriteAllText(SetAsidePath, "old game");
        using FileStream holder = new(SetAsidePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Act
        Result result = _sut.DeleteSetAside(DatFilePath);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        File.Exists(SetAsidePath).ShouldBeTrue();
    }

    [Fact]
    public void DeleteGameFile_AFileWindowsRefusesToDelete_SaysWindowsRefuses()
    {
        // Arrange
        WriteGameFile();
        Icacls($"\"{DatFilePath}\" /deny *S-1-1-0:(DE)");
        Icacls($"\"{_directory}\" /deny *S-1-1-0:(DC)");

        // Act
        Result result = _sut.DeleteGameFile(DatFilePath);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.AccessDeniedCode);
        File.Exists(DatFilePath).ShouldBeTrue();
    }

    [Fact]
    public void Inspect_AGameFileThatCannotBeRead_DoesNotCountAsInUse()
    {
        // Arrange: a file no program writes is not "the launcher still writing"; the settle finds no DAT header in it.
        WriteGameFile();
        Icacls($"\"{DatFilePath}\" /deny *S-1-1-0:(RD)");

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.HasGameFile.ShouldBeTrue();
        state.IsGameFileInUse.ShouldBeFalse();
    }

    [Fact]
    public void ResetPatchState_ALedgerAnotherProgramHolds_KeepsItAndMarksNothingClean()
    {
        // Arrange
        DesktopPatchFiles files = new(Path.Combine(_directory, "data", "polish.txt"), Path.Combine(_directory, "data", "version.txt"));
        Directory.CreateDirectory(Path.Combine(_directory, "data"));
        string ledger = files.WorkingTranslationFilePath + ".ledger";
        File.WriteAllText(ledger, "ledger");
        Result result;
        using (new FileStream(ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // Act
            result = _sut.ResetPatchState(files);
        }

        // Assert: the old file may still go back, and it needs its ledger (ADR-0047 §4).
        result.IsFailure.ShouldBeTrue();
        File.Exists(ledger).ShouldBeTrue();
        _sut.ReadMarks(files).IsClean.ShouldBeFalse();
    }

    [Fact]
    public void ResetPatchState_AFileBeforeTheLedgerThatCannotGo_KeepsTheLedger()
    {
        // Arrange: the ledger goes last, so a reset cut short keeps it with the old file it describes (ADR-0047 §4).
        DesktopPatchFiles files = new(Path.Combine(_directory, "data", "polish.txt"), Path.Combine(_directory, "data", "version.txt"));
        Directory.CreateDirectory(Path.Combine(_directory, "data"));
        string ledger = files.WorkingTranslationFilePath + ".ledger";
        string snapshot = files.WorkingTranslationFilePath + ".iterations";
        File.WriteAllText(ledger, "ledger");
        File.WriteAllText(snapshot, "snapshot");
        Result result;
        using (new FileStream(snapshot, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // Act
            result = _sut.ResetPatchState(files);
        }

        // Assert
        result.IsFailure.ShouldBeTrue();
        File.Exists(ledger).ShouldBeTrue();
        _sut.ReadMarks(files).IsClean.ShouldBeFalse();
    }

    private static void Icacls(string arguments)
    {
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "icacls.exe"),
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
    }

    private void WriteGameFile()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(DatFilePath, "game");
    }
}

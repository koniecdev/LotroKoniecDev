using System.Buffers.Binary;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;
using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The files of the desktop app's clean start against the real filesystem (spec 0022): the game file is renamed
/// in its own folder and back, never copied, and the patch state goes only when it is reset. A file another
/// program holds is a Windows case, in <c>Tests.Infrastructure</c>.
/// </summary>
public sealed class CleanStartFilesTests : IDisposable
{
    private const uint DatHeaderMagic = 0x5442;

    private const int DatHeaderMagicOffset = 0x140;

    private const int DatHeaderFileLengthOffset = 0x148;

    private const int DatHeaderEnd = 0x14C;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"lotro-clean-start-tests-{Guid.NewGuid():N}");

    private readonly CleanStartFiles _sut = new();

    private string GameFolder => Path.Combine(_root, "game");

    private string DatFilePath => Path.Combine(GameFolder, DatFileConstants.DatFileName);

    private string SetAsidePath => Path.Combine(GameFolder, DatFileConstants.SetAsideDatFileName);

    private DesktopPatchFiles Files => new(
        Path.Combine(_root, "data", "games", "key", "polish.txt"),
        Path.Combine(_root, "data", "games", "key", "last_known_game_version.txt"));

    public void Dispose()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Inspect_AGameFolder_ReadsWhatItHolds()
    {
        // Arrange
        WriteGameFile("game");
        File.WriteAllText(SetAsidePath, "old game");
        File.WriteAllText(Path.Combine(GameFolder, DatFileConstants.LauncherFileName), "launcher");

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.ShouldBe(new CleanStartFileState(
            HasGameFile: true,
            HasSetAside: true,
            HasLauncher: true,
            GameFileLength: 4,
            GameFileRecordedLength: null,
            SetAsideLength: 8,
            IsGameFileInUse: false));
    }

    [Theory]
    [InlineData(0x14C, 0x14C)]
    [InlineData(4096, 4096)]
    [InlineData(4096, 1_910_505_472)]
    public void Inspect_AGameFileWithADatHeader_ReadsTheLengthItRecords(int fileLength, uint recordedLength)
    {
        // Arrange: the last row is a file the launcher stopped writing, which holds less than its header records.
        WriteGameFile(DatFile(fileLength, DatHeaderMagic, recordedLength));

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.GameFileRecordedLength.ShouldBe((long)recordedLength);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x14B)]
    public void Inspect_AGameFileShorterThanADatHeader_RecordsNoLength(int fileLength)
    {
        // Arrange
        WriteGameFile(DatFile(fileLength, DatHeaderMagic, 1000));

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert: the file is still there, so the settle judges it instead of taking it as missing.
        state.HasGameFile.ShouldBeTrue();
        state.GameFileRecordedLength.ShouldBeNull();
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0x4254u)]
    public void Inspect_AGameFileWithAWrongMagic_RecordsNoLength(uint magic)
    {
        // Arrange
        WriteGameFile(DatFile(4096, magic, 4096));

        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.HasGameFile.ShouldBeTrue();
        state.GameFileRecordedLength.ShouldBeNull();
    }

    [Fact]
    public void ForgetStoredHash_AfterAPatch_DeletesOnlyTheGameVersionFile()
    {
        // Arrange
        Directory.CreateDirectory(Path.GetDirectoryName(Files.WorkingTranslationFilePath)!);
        string ledger = Files.WorkingTranslationFilePath + ".ledger";
        File.WriteAllText(Files.GameVersionFilePath, "stored hash");
        File.WriteAllText(ledger, "ledger");

        // Act
        Result result = _sut.ForgetStoredHash(Files);

        // Assert: the ledger stays with the game file it describes until the reset.
        result.IsSuccess.ShouldBeTrue();
        File.Exists(Files.GameVersionFilePath).ShouldBeFalse();
        File.Exists(ledger).ShouldBeTrue();
    }

    [Fact]
    public void Inspect_AFolderThatIsGone_HoldsNothing()
    {
        // Act
        CleanStartFileState state = _sut.Inspect(DatFilePath);

        // Assert
        state.ShouldBe(new CleanStartFileState(false, false, false, 0, null, 0, false));
    }

    [Fact]
    public void Inspect_APathWindowsCannotRead_HoldsNothing()
    {
        // Arrange: config.json is input from outside (ADR-0067 §7), so a hand edit can put any character in the path.
        string path = Path.Combine(_root, "ga\0me", DatFileConstants.DatFileName);

        // Act
        CleanStartFileState state = _sut.Inspect(path);

        // Assert
        state.ShouldBe(new CleanStartFileState(false, false, false, 0, null, 0, false));
    }

    [Fact]
    public void SetAside_TheGameFile_RenamesItNextToWhereItWas()
    {
        // Arrange
        WriteGameFile("polish game");

        // Act
        Result result = _sut.SetAside(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.Exists(DatFilePath).ShouldBeFalse();
        File.ReadAllText(SetAsidePath).ShouldBe("polish game");
    }

    [Fact]
    public void SetAside_AFileAlreadySetAside_KeepsBothAndFails()
    {
        // Arrange: the old file must never be lost to a second move.
        WriteGameFile("new");
        File.WriteAllText(SetAsidePath, "old");

        // Act
        Result result = _sut.SetAside(DatFilePath);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.CleanStart.FileSystemErrorCode);
        File.ReadAllText(DatFilePath).ShouldBe("new");
        File.ReadAllText(SetAsidePath).ShouldBe("old");
    }

    [Fact]
    public void PutBack_TheFileSetAside_RenamesItBack()
    {
        // Arrange
        Directory.CreateDirectory(GameFolder);
        File.WriteAllText(SetAsidePath, "polish game");

        // Act
        Result result = _sut.PutBack(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.Exists(SetAsidePath).ShouldBeFalse();
        File.ReadAllText(DatFilePath).ShouldBe("polish game");
    }

    [Fact]
    public void PutBack_OverANewGameFile_KeepsBothAndFails()
    {
        // Arrange
        WriteGameFile("new");
        File.WriteAllText(SetAsidePath, "old");

        // Act
        Result result = _sut.PutBack(DatFilePath);

        // Assert
        result.IsFailure.ShouldBeTrue();
        File.ReadAllText(DatFilePath).ShouldBe("new");
        File.ReadAllText(SetAsidePath).ShouldBe("old");
    }

    [Fact]
    public void DeleteSetAside_AReadOnlyFile_DeletesIt()
    {
        // Arrange
        Directory.CreateDirectory(GameFolder);
        File.WriteAllText(SetAsidePath, "old");
        File.SetAttributes(SetAsidePath, FileAttributes.ReadOnly);

        // Act
        Result result = _sut.DeleteSetAside(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        File.Exists(SetAsidePath).ShouldBeFalse();
    }

    [Fact]
    public void DeleteGameFile_AFileThatIsGone_IsDoneAlready()
    {
        // Act
        Result result = _sut.DeleteGameFile(DatFilePath);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void RequestCleanStart_AGameWithNoFolderYet_IsReadBack()
    {
        // Act
        Result result = _sut.RequestCleanStart(Files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _sut.ReadMarks(Files).ShouldBe(new CleanStartMarks(IsRequested: true, IsClean: false));
    }

    [Fact]
    public void WithdrawCleanStart_ARequestWaiting_DropsItAndKeepsTheCleanMark()
    {
        // Arrange
        _sut.ResetPatchState(Files);
        _sut.RequestCleanStart(Files);

        // Act
        Result result = _sut.WithdrawCleanStart(Files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _sut.ReadMarks(Files).ShouldBe(new CleanStartMarks(IsRequested: false, IsClean: true));
    }

    [Fact]
    public void WithdrawCleanStart_NoRequest_IsDoneAlready()
    {
        // Act
        Result result = _sut.WithdrawCleanStart(Files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _sut.ReadMarks(Files).IsRequested.ShouldBeFalse();
    }

    [Fact]
    public void ResetPatchState_AfterAPatch_DeletesTheStateTheNextPatchWouldSkipOnAndMarksTheFileClean()
    {
        // Arrange
        string[] state =
        [
            Files.WorkingTranslationFilePath + ".ledger",
            Files.WorkingTranslationFilePath + ".iterations",
            Files.GameVersionFilePath
        ];
        Directory.CreateDirectory(Path.GetDirectoryName(Files.WorkingTranslationFilePath)!);
        File.WriteAllText(Files.WorkingTranslationFilePath, "the working copy");
        foreach (string file in state)
        {
            File.WriteAllText(file, "state");
        }

        _sut.RequestCleanStart(Files);

        // Act
        Result result = _sut.ResetPatchState(Files);

        // Assert: the working copy stays, so a run with no network still has a file to patch from.
        result.IsSuccess.ShouldBeTrue();
        state.Where(File.Exists).ShouldBeEmpty();
        File.Exists(Files.WorkingTranslationFilePath).ShouldBeTrue();
        _sut.ReadMarks(Files).ShouldBe(new CleanStartMarks(IsRequested: false, IsClean: true));
    }

    [Fact]
    public void RequestCleanStart_AFolderInTheWayOfTheMark_FailsAndRequestsNothing()
    {
        // Arrange
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Files.WorkingTranslationFilePath)!, "clean-start-requested"));

        // Act
        Result result = _sut.RequestCleanStart(Files);

        // Assert: „Napraw teksty” then shows its failure instead of throwing on the UI thread.
        result.IsFailure.ShouldBeTrue();
        _sut.ReadMarks(Files).IsRequested.ShouldBeFalse();
    }

    [Fact]
    public void ResetPatchState_AFolderInTheWayOfTheCleanMark_FailsAndMarksNothingClean()
    {
        // Arrange
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Files.WorkingTranslationFilePath)!, "clean-game-file"));

        // Act
        Result result = _sut.ResetPatchState(Files);

        // Assert
        result.IsFailure.ShouldBeTrue();
        _sut.ReadMarks(Files).IsClean.ShouldBeFalse();
    }

    [Fact]
    public void ForgetCleanGameFile_AfterAReset_DropsTheMark()
    {
        // Arrange
        _sut.ResetPatchState(Files);

        // Act
        Result result = _sut.ForgetCleanGameFile(Files);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        _sut.ReadMarks(Files).IsClean.ShouldBeFalse();
    }

    /// <summary>
    /// A file of <paramref name="length"/> zero bytes, with <paramref name="magic"/> at 0x140 and
    /// <paramref name="recordedLength"/> at 0x148, both 32-bit little-endian, as far as they fit.
    /// </summary>
    private static byte[] DatFile(int length, uint magic, uint recordedLength)
    {
        byte[] bytes = new byte[Math.Max(length, DatHeaderEnd)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(DatHeaderMagicOffset), magic);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(DatHeaderFileLengthOffset), recordedLength);
        return bytes[..length];
    }

    /// <remarks>ASCII text, so the length in bytes is the number of letters.</remarks>
    private void WriteGameFile(string text)
    {
        Directory.CreateDirectory(GameFolder);
        File.WriteAllText(DatFilePath, text);
    }

    private void WriteGameFile(byte[] content)
    {
        Directory.CreateDirectory(GameFolder);
        File.WriteAllBytes(DatFilePath, content);
    }
}

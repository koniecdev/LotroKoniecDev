using System.Buffers.Binary;
using LotroKoniecDev.Application.Features.Patching;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.Tests.Unit.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>
/// The font step of a launch (ADR-0083 §3 and §5) over a DAT kept in memory. The step catches every exception, so
/// each test of a failure it expects also checks that no exception was logged. Which numbers are replaced is in
/// <see cref="Models.GameFontRuleTests"/>.
/// </summary>
public sealed class GameFontServiceTests : IDisposable
{
    private const string DatFilePath = "/game/client_local_English.dat";
    private const int SharedStyles = 0x22000002;
    private const int DeedLog = 0x22000045;
    private const int OtherLayout = 0x22000060;
    private const int DefaultFont = 0x58000000;
    private const int TextFile = 0x25000001;
    private const int VerdanaBold16 = 0x420000FD;
    private const int LucidaConsole12 = 0x42000028;
    private const int Verdana14 = 0x42000001;
    private const int Verdana16 = 0x42000018;
    private const int Version = 7;
    private const int Iteration = 26739;
    private const int NewIteration = 26751;

    private readonly InMemoryDatFileHandler _dat = new();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly GameFontService _sut;

    public void Dispose()
    {
        _loggerFactory.Dispose();
        _dat.Dispose();
    }

    [Fact]
    public void ReplaceFonts_RecordsThatNameAFontWithoutPolishLetters_ShouldChangeOnlyTheNumbers()
    {
        // Arrange
        _dat.AddRecord(OtherLayout, Layout(Verdana16), Version, Iteration);
        _dat.AddTextSubFile(TextFile, "Test", Iteration);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(Verdana16));
        _dat.RecordOf(DeedLog).Data.ShouldBe(Layout(Verdana14));
        _dat.RecordOf(DefaultFont).Data.ShouldBe(DefaultFontRecord(Verdana14));
        _dat.RecordOf(OtherLayout).Data.ShouldBe(Layout(Verdana16));
        _dat.WriteCount.ShouldBe(3);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Level == LogLevel.Information);
    }

    [Theory]
    [InlineData(SharedStyles)]
    [InlineData(DeedLog)]
    [InlineData(DefaultFont)]
    public void ReplaceFonts_AChangedRecord_ShouldKeepItsSizeVersionAndIteration(int fileId)
    {
        // Arrange: so the launcher and the next update see the same records as before (ADR-0083 §2).
        int sizeBefore = _dat.RecordOf(fileId).Data.Length;

        // Act
        _sut.ReplaceFonts(DatFilePath);

        // Assert
        (byte[] data, int version, int iteration) = _dat.RecordOf(fileId);
        data.Length.ShouldBe(sizeBefore);
        version.ShouldBe(Version);
        iteration.ShouldBe(Iteration);
    }

    [Fact]
    public void ReplaceFonts_ASecondRun_ShouldNotOpenTheFileForWriting()
    {
        // Arrange
        _sut.ReplaceFonts(DatFilePath);
        int writeOpensAfterFirstRun = _dat.WriteOpenCount;

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        writeOpensAfterFirstRun.ShouldBe(1);
        _dat.WriteOpenCount.ShouldBe(writeOpensAfterFirstRun);
        _loggerFactory.Entries[^1].Message.ShouldBe("Fonts: no number to replace");
    }

    [Fact]
    public void ReplaceFonts_AfterAnUpdateBroughtAnOldNumberBack_ShouldReplaceItAgain()
    {
        // Arrange
        _sut.ReplaceFonts(DatFilePath);
        _dat.AddRecord(SharedStyles, Layout(Verdana14, VerdanaBold16), Version, NewIteration);

        // Act
        _sut.ReplaceFonts(DatFilePath);

        // Assert
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(Verdana14, Verdana16));
        _dat.RecordOf(SharedStyles).Iteration.ShouldBe(NewIteration);
    }

    [Fact]
    public void ReplaceFonts_TheFileCannotBeOpened_ShouldNotCallItDamaged()
    {
        // Arrange: another handle holds the file.
        _dat.Open(DatFilePath, DatFileAccess.Read);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.WriteOpenCount.ShouldBe(0);
        _loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_AnEmptyListOfRecords_ShouldNotCallTheFileDamaged()
    {
        // Arrange
        InMemoryDatFileHandler emptyDat = new();
        GameFontService sut = new(emptyDat, _loggerFactory.CreateLogger<GameFontService>());

        // Act
        bool isGameFileDamaged = sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        emptyDat.WriteOpenCount.ShouldBe(0);
        _loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Theory]
    [InlineData(SharedStyles)]
    [InlineData(DeedLog)]
    [InlineData(DefaultFont)]
    public void ReplaceFonts_ARequiredRecordIsMissing_ShouldCallTheFileDamagedAndWriteNothing(int missingFileId)
    {
        // Arrange
        _dat.RemoveSubFile(missingFileId);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeTrue();
        _dat.WriteOpenCount.ShouldBe(0);
        CapturingLoggerFactory.LogEntry entry = _loggerFactory.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Error);
        entry.Message.ShouldContain($"{missingFileId:X8}");
        entry.Exception.ShouldBeNull();
    }

    [Fact]
    public void ReplaceFonts_ARequiredRecordIsMissingAndNoNumberIsLeft_ShouldStillCallTheFileDamaged()
    {
        // Arrange: the fonts were changed before, so only the check of the list can notice the loss.
        _sut.ReplaceFonts(DatFilePath);
        _dat.RemoveSubFile(SharedStyles);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeTrue();
    }

    [Fact]
    public void ReplaceFonts_ARequiredRecordDisappearsBeforeTheWrite_ShouldCallTheFileDamagedAndWriteNothing()
    {
        // Arrange
        _dat.BeforeWriteOpen = () => _dat.RemoveSubFile(DeedLog);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeTrue();
        _dat.WriteCount.ShouldBe(0);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Theory]
    [InlineData(SharedStyles)]
    [InlineData(DeedLog)]
    [InlineData(DefaultFont)]
    public void ReplaceFonts_ARecordCannotBeRead_ShouldLeaveItAloneAndChangeTheOthers(int unreadableFileId)
    {
        // Arrange
        byte[] before = _dat.RecordOf(unreadableFileId).Data;
        _dat.FailingReads.Add(unreadableFileId);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(unreadableFileId).Data.ShouldBe(before);
        _dat.WriteCount.ShouldBe(2);
        _loggerFactory.Entries.Where(entry => entry.Level == LogLevel.Warning)
            .ShouldHaveSingleItem("the two searches of one run log a record once").Message.ShouldContain($"{unreadableFileId:X8}");
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_ARecordThatCannotNameAFont_ShouldNotBeRead()
    {
        // Arrange: the game file holds over 300,000 such records, and reading them would slow down every launch.
        _dat.AddTextSubFile(TextFile, "Test", Iteration);
        _dat.FailingReads.Add(TextFile);

        // Act
        _sut.ReplaceFonts(DatFilePath);

        // Assert
        _loggerFactory.Entries.ShouldNotContain(
            entry => entry.Level == LogLevel.Warning, "a record that cannot be read is logged as a warning");
    }

    [Fact]
    public void ReplaceFonts_OnlyTwoNumbersInTheDefaultFontRecord_ShouldNotOpenTheFileForWriting()
    {
        // Arrange: nothing says which of the two is the font, so the step has nothing to do, on every launch.
        _sut.ReplaceFonts(DatFilePath);
        byte[] twoNumbers = [.. DefaultFontRecord(LucidaConsole12), .. DefaultFontRecord(LucidaConsole12)];
        _dat.AddRecord(DefaultFont, twoNumbers, Version, NewIteration);
        int writeOpensBefore = _dat.WriteOpenCount;

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.WriteOpenCount.ShouldBe(writeOpensBefore);
        _dat.RecordOf(DefaultFont).Data.ShouldBe(twoNumbers);
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_TheFileDoesNotHoldOneNewFont_ShouldReplaceOnlyTheNumbersOfTheOtherOne()
    {
        // Arrange: a number of a font that is gone could leave the text with no font at all.
        _dat.RemoveSubFile(Verdana14);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(Verdana16));
        _dat.RecordOf(DeedLog).Data.ShouldBe(Layout(LucidaConsole12));
        _dat.RecordOf(DefaultFont).Data.ShouldBe(DefaultFontRecord(LucidaConsole12));
        _loggerFactory.Entries.Count(entry => entry.Level == LogLevel.Warning)
            .ShouldBe(2, "one line for each of the two records that keep the old number");
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_TheFileHoldsNeitherNewFont_ShouldNotOpenItForWriting()
    {
        // Arrange
        _dat.RemoveSubFile(Verdana14);
        _dat.RemoveSubFile(Verdana16);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.WriteOpenCount.ShouldBe(0);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_NoRightToWrite_ShouldChangeNothingAndNotCallTheFileDamaged()
    {
        // Arrange: a player who chose „Nie teraz” when the app asked for the right to change the folder.
        _dat.RefuseWriteAccess = true;

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(VerdanaBold16));
        _loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_AWriteFails_ShouldKeepTheOldRecordAndChangeTheOthers()
    {
        // Arrange
        _dat.FailingWrites.Add(SharedStyles);

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(VerdanaBold16));
        _dat.RecordOf(SharedStyles).Version.ShouldBe(Version);
        _dat.RecordOf(SharedStyles).Iteration.ShouldBe(Iteration);
        _dat.RecordOf(DeedLog).Data.ShouldBe(Layout(Verdana14));
        _dat.RecordOf(DefaultFont).Data.ShouldBe(DefaultFontRecord(Verdana14));
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_AWriteFails_ShouldLogHowManyRecordsWereChanged()
    {
        // Arrange
        _dat.FailingWrites.Add(SharedStyles);

        // Act
        _sut.ReplaceFonts(DatFilePath);

        // Assert
        _loggerFactory.Entries.ShouldContain(
            entry => entry.Level == LogLevel.Information && entry.Message.Contains("2 of 3 record(s)"));
    }

    [Fact]
    public void ReplaceFonts_ADeleteIsRefused_ShouldKeepTheOldRecordAndChangeTheOthers()
    {
        // Arrange: the record is still there, so nothing may be put back. A put back would end as a lost record here.
        _dat.RefusedDeletes.Add(SharedStyles);
        _dat.RefusePutBack = true;

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(VerdanaBold16));
        _dat.RecordOf(DeedLog).Data.ShouldBe(Layout(Verdana14));
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_ARecordIsLost_ShouldCallTheFileDamagedAndStop()
    {
        // Arrange
        _dat.FailingWrites.Add(DeedLog);
        _dat.RefusePutBack = true;

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeTrue();
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(Verdana16));
        _dat.Holds(DeedLog).ShouldBeFalse();
        _dat.RecordOf(DefaultFont).Data.ShouldBe(DefaultFontRecord(LucidaConsole12));
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Error);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplaceFonts_TheSaveFails_ShouldCallTheFileDamagedOnlyWhenARecordWasLost(bool isRecordLost)
    {
        // Arrange
        _dat.RefuseSave = true;
        if (isRecordLost)
        {
            _dat.FailingWrites.Add(DeedLog);
            _dat.RefusePutBack = true;
        }

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBe(isRecordLost);
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Warning);
        _loggerFactory.Entries.ShouldNotContain(entry => entry.Level == LogLevel.Information);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_AfterASaveThatFailed_ShouldTryAgain()
    {
        // Arrange
        _dat.RefuseSave = true;
        _sut.ReplaceFonts(DatFilePath);
        _dat.RefuseSave = false;

        // Act
        _sut.ReplaceFonts(DatFilePath);

        // Assert
        _dat.RecordOf(SharedStyles).Data.ShouldBe(Layout(Verdana16));
        _dat.RecordOf(DefaultFont).Data.ShouldBe(DefaultFontRecord(Verdana14));
    }

    [Fact]
    public void ReplaceFonts_TheListThrows_ShouldLogItAndCloseTheFile()
    {
        // Arrange
        InvalidOperationException exception = new("native fault");
        _dat.ListException = exception;

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _loggerFactory.Entries.ShouldHaveSingleItem().Exception.ShouldBeSameAs(exception);
        _dat.Open(DatFilePath, DatFileAccess.Read).IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplaceFonts_TheSaveThrows_ShouldLogItCloseTheFileAndNotHideALostRecord(bool isRecordLost)
    {
        // Arrange
        InvalidOperationException exception = new("native fault");
        _dat.FlushException = exception;
        if (isRecordLost)
        {
            _dat.FailingWrites.Add(DeedLog);
            _dat.RefusePutBack = true;
        }

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBe(isRecordLost);
        _loggerFactory.Entries.ShouldContain(entry => entry.Level == LogLevel.Error && entry.Exception == exception);
        _dat.Open(DatFilePath, DatFileAccess.Read).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void ReplaceFonts_ARecordGrewBeforeTheWrite_ShouldChangeTheNewContent()
    {
        // Arrange: the launcher replaced the record after the search. Its old bytes must never come back.
        _dat.BeforeWriteOpen = () =>
            _dat.AddRecord(SharedStyles, Layout(Verdana14, Verdana14, VerdanaBold16), Version + 1, NewIteration);

        // Act
        _sut.ReplaceFonts(DatFilePath);

        // Assert
        (byte[] data, int version, int iteration) = _dat.RecordOf(SharedStyles);
        data.ShouldBe(Layout(Verdana14, Verdana14, Verdana16));
        version.ShouldBe(Version + 1);
        iteration.ShouldBe(NewIteration);
        _loggerFactory.Entries.ShouldAllBe(entry => entry.Exception == null);
    }

    [Fact]
    public void ReplaceFonts_NoNumberIsLeftBeforeTheWrite_ShouldWriteNothing()
    {
        // Arrange
        _dat.BeforeWriteOpen = () =>
        {
            _dat.AddRecord(SharedStyles, Layout(Verdana14), Version, NewIteration);
            _dat.AddRecord(DeedLog, Layout(Verdana14), Version, NewIteration);
            _dat.AddRecord(DefaultFont, DefaultFontRecord(Verdana14), Version, NewIteration);
        };

        // Act
        bool isGameFileDamaged = _sut.ReplaceFonts(DatFilePath);

        // Assert
        isGameFileDamaged.ShouldBeFalse();
        _dat.WriteCount.ShouldBe(0);
        _dat.Open(DatFilePath, DatFileAccess.Read).IsSuccess.ShouldBeTrue();
        _loggerFactory.Entries.ShouldHaveSingleItem("a save is always logged, also one that worked")
            .Message.ShouldBe("Fonts: no number to replace");
    }

    public GameFontServiceTests()
    {
        _sut = new GameFontService(_dat, _loggerFactory.CreateLogger<GameFontService>());

        _dat.AddRecord(SharedStyles, Layout(VerdanaBold16), Version, Iteration);
        _dat.AddRecord(DeedLog, Layout(LucidaConsole12), Version, Iteration);
        _dat.AddRecord(DefaultFont, DefaultFontRecord(LucidaConsole12), Version, Iteration);
        _dat.AddNonTextSubFile(Verdana14, Iteration);
        _dat.AddNonTextSubFile(Verdana16, Iteration);
    }

    /// <summary>A layout whose elements name these fonts, each right after the id of the font property.</summary>
    private static byte[] Layout(params int[] fonts) =>
        [0x01, .. fonts.SelectMany<int, byte>(font => [0xE9, 0x06, 0x00, 0x00, .. Number(font), 0xFF])];

    private static byte[] DefaultFontRecord(int font) => [0x01, 0x02, 0x03, .. Number(font), 0x04];

    private static byte[] Number(int value)
    {
        byte[] bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }
}

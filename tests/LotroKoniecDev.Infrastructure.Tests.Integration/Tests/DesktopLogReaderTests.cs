using System.Text;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The end of the app's log and of the installer's (spec 0020, #1723). A log a live writer holds open needs Windows, so
/// it lives in <c>Tests.Infrastructure</c>.
/// </summary>
public sealed class DesktopLogReaderTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"lotro-log-reader-tests-{Guid.NewGuid():N}.log");

    private readonly DesktopLogReader _sut;

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void ReadTail_ALongLog_GivesTheLast200Lines()
    {
        // Arrange
        File.WriteAllText(_path, string.Concat(Enumerable.Range(1, 300).Select(line => $"wiersz {line}\n")));

        // Act
        string tail = _sut.ReadTail(_sut.ReadLength());

        // Assert
        tail.ShouldStartWith("wiersz 101\n");
        tail.ShouldEndWith("wiersz 300\n");
    }

    [Fact]
    public void ReadTail_LinesAddedAfterTheGivenLength_AreLeftOut()
    {
        // Arrange: the next start writes its own lines before it asks about the crash.
        File.WriteAllText(_path, "the crash\n");
        long lengthAtTheCrash = _sut.ReadLength();
        File.AppendAllText(_path, "the next start\n");

        // Act
        string tail = _sut.ReadTail(lengthAtTheCrash);

        // Assert
        tail.ShouldBe("the crash\n");
    }

    [Fact]
    public void ReadTail_ALogShorterThanTheGivenLength_GivesNothing()
    {
        // Arrange: the player deleted the log, so these are not the lines of the run that crashed.
        File.WriteAllText(_path, "a new log\n");

        // Act
        string tail = _sut.ReadTail(_sut.ReadLength() + 1);

        // Assert
        tail.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10)]
    public void ReadTail_AMissingLog_GivesNothingAndDoesNotThrow(long length)
    {
        _sut.ReadTail(length).ShouldBeEmpty();
        _sut.ReadLength().ShouldBe(0);
    }

    [Theory]
    [InlineData("the last line: zażółć\n", "the last line: zażółć\n")]
    [InlineData("", "")]
    public void ReadTail_TheByteLimitFallsInsideALine_LeavesThatLineOut(string lastLine, string expected)
    {
        // Arrange: one line longer than the limit, of letters that take two bytes.
        string longLine = @"C:\Users\Kasia " + new string('ż', DesktopLogTail.MaxBytes) + (lastLine.Length == 0 ? string.Empty : "\n");
        File.WriteAllText(_path, longLine + lastLine, new UTF8Encoding(false));

        // Act
        string tail = _sut.ReadTail(_sut.ReadLength());

        // Assert
        tail.ShouldBe(expected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ReadTail_ALengthThatHoldsNothing_GivesNothingFromAnExistingLog(long length)
    {
        // Arrange: 0 is what a crash keeps when the log could not be read then.
        File.WriteAllText(_path, "a line of a later run\n");

        // Act
        string tail = _sut.ReadTail(length);

        // Assert
        tail.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadTail_ALogWrittenAsInnoSetupWritesIt_GivesItsLinesWithoutTheUtf8Mark(bool startsWithTheMark)
    {
        // Arrange: Inno Setup starts its log with the UTF-8 mark and ends each line with CR LF.
        File.WriteAllText(
            _path,
            "2026-12-20 21:05:27.415   Log opened. (Time zone: UTC+01:00)\r\n2026-12-20 21:05:37.299   Log closed.\r\n",
            new UTF8Encoding(startsWithTheMark));

        // Act
        string tail = _sut.ReadTail(_sut.ReadLength());

        // Assert
        tail.ShouldBe("2026-12-20 21:05:27.415   Log opened. (Time zone: UTC+01:00)\r\n2026-12-20 21:05:37.299   Log closed.\r\n");
    }

    [Fact]
    public void ReadTail_ALogOfOnlyTheUtf8Mark_GivesNothing()
    {
        // Arrange
        File.WriteAllBytes(_path, Encoding.UTF8.Preamble.ToArray());

        // Act
        string tail = _sut.ReadTail(_sut.ReadLength());

        // Assert
        tail.ShouldBeEmpty();
    }

    [Fact]
    public void ReadTail_AReaderOfAllLines_GivesALogOfMoreThan200LinesWhole()
    {
        // Arrange: the installer's log holds one attempt, so its report keeps every line (owner decision on #1723).
        string log = string.Concat(Enumerable.Range(1, 300).Select(line => $"wiersz {line}\r\n"));
        File.WriteAllText(_path, log, new UTF8Encoding(true));
        DesktopLogReader sut = new(_path, DesktopLogTail.AllLines);

        // Act
        string tail = sut.ReadTail(sut.ReadLength());

        // Assert
        tail.ShouldBe(log);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NoLineToKeep_Throws(int maxLines)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => new DesktopLogReader(_path, maxLines));
    }

    [Fact]
    public void LogFolder_AnyLog_IsTheFolderThatHoldsIt()
    {
        _sut.LogFolder.ShouldBe(Path.GetDirectoryName(Path.GetFullPath(_path)));
    }

    public DesktopLogReaderTests()
    {
        _sut = new DesktopLogReader(_path);
    }
}

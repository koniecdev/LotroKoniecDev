using System.Text;
using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class DesktopLogTailTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(199, 199)]
    [InlineData(200, 200)]
    [InlineData(201, 200)]
    [InlineData(1000, 200)]
    public void Fit_ALogOfManyLines_KeepsTheLast200(int lines, int expectedLines)
    {
        // Arrange
        string log = string.Concat(Enumerable.Range(1, lines).Select(line => $"line {line}\n"));

        // Act
        string tail = DesktopLogTail.Fit(log);

        // Assert
        tail.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(expectedLines);
        tail.ShouldStartWith($"line {lines - expectedLines + 1}\n");
        tail.ShouldEndWith($"line {lines}\n");
    }

    [Fact]
    public void Fit_ALogWhoseLastLineIsNotClosed_CountsItAsALine()
    {
        // Arrange
        string log = string.Concat(Enumerable.Range(1, 200).Select(line => $"line {line}\n")) + "line 201";

        // Act
        string tail = DesktopLogTail.Fit(log);

        // Assert
        tail.ShouldStartWith("line 2\n");
        tail.ShouldEndWith("line 201");
    }

    [Fact]
    public void Fit_LinesOverTheByteLimit_KeepsOnlyWholeLines()
    {
        // Arrange: three lines of Polish letters, two bytes each, and only the last two fit.
        string line = new string('ż', DesktopLogTail.MaxBytes / 5) + "\n";

        // Act
        string tail = DesktopLogTail.Fit(@"C:\Users\Kasia " + line + line + line);

        // Assert: a path cut in the middle would keep the name and lose the folder that marks it.
        tail.ShouldBe(line + line);
        Encoding.UTF8.GetByteCount(tail).ShouldBeLessThanOrEqualTo(DesktopLogTail.MaxBytes);
    }

    [Theory]
    [InlineData(DesktopLogTail.MaxBytes, true)]
    [InlineData(DesktopLogTail.MaxBytes + 1, false)]
    public void Fit_OneLineAtTheByteLimit_IsKeptWholeOrLeftOut(int length, bool isKept)
    {
        // Act
        string tail = DesktopLogTail.Fit(new string('a', length));

        // Assert
        tail.Length.ShouldBe(isKept ? length : 0);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\n\n")]
    [InlineData("a")]
    [InlineData("a\n\nb")]
    public void Fit_AShortLogWithEmptyLines_StaysWhole(string log)
    {
        DesktopLogTail.Fit(log).ShouldBe(log);
    }

    [Fact]
    public void Fit_AnEmptyLog_StaysEmpty()
    {
        DesktopLogTail.Fit(string.Empty).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(999, 999)]
    [InlineData(DesktopLogTail.AllLines, 1000)]
    public void Fit_ALineLimit_KeepsThatManyOfTheLastLines(int maxLines, int expectedLines)
    {
        // Arrange
        string log = string.Concat(Enumerable.Range(1, 1000).Select(line => $"line {line}\r\n"));

        // Act
        string tail = DesktopLogTail.Fit(log, maxLines);

        // Assert
        tail.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(expectedLines);
        tail.ShouldStartWith($"line {1000 - expectedLines + 1}\r\n");
    }

    [Fact]
    public void Fit_AllLinesOverTheByteLimit_StillKeepsOnlyWhatFits()
    {
        // Arrange: the installer's log has no line limit, only the byte limit (#1723).
        string line = new string('ż', DesktopLogTail.MaxBytes / 5) + "\r\n";

        // Act
        string tail = DesktopLogTail.Fit(line + line + line, DesktopLogTail.AllLines);

        // Assert
        tail.ShouldBe(line + line);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Fit_NoLineToKeep_Throws(int maxLines)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => DesktopLogTail.Fit("a\n", maxLines));
    }
}

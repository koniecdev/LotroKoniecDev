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

    [Theory]
    [InlineData("ż")]
    [InlineData("🗡")]
    public void Fit_LinesOverTheByteLimit_KeepsTheirEndAndCutsNoLetterInHalf(string letter)
    {
        // Arrange
        string log = "a" + string.Concat(Enumerable.Repeat(letter, DesktopLogTail.MaxBytes));

        // Act
        string tail = DesktopLogTail.Fit(log);

        // Assert
        Encoding.UTF8.GetByteCount(tail).ShouldBe(DesktopLogTail.MaxBytes);
        tail.Replace(letter, string.Empty, StringComparison.Ordinal).ShouldBeEmpty();
    }

    [Fact]
    public void Fit_AnEmptyLog_StaysEmpty()
    {
        DesktopLogTail.Fit(string.Empty).ShouldBeEmpty();
    }
}

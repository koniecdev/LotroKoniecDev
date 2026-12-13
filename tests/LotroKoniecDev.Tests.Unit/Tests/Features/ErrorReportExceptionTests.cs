using System.Globalization;
using System.Linq.Expressions;
using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class ErrorReportExceptionTests
{
    [Fact]
    public async Task From_AnAsyncMethodThatThrew_NamesTheMethodAndNotTheCompilersClass()
    {
        // Arrange
        Exception thrown = await Should.ThrowAsync<InvalidOperationException>(FailLaterAsync);

        // Act
        ErrorReportException report = ErrorReportException.From(thrown);

        // Assert: the compiler's class holds a number that moves when a method is added above.
        ErrorReportFrame own = report.Frames[0];
        own.Module.ShouldBe(typeof(ErrorReportExceptionTests).FullName);
        own.Function.ShouldBe(nameof(FailLaterAsync));
    }

    [Fact]
    public void From_AThrownException_KeepsTheFileNameWithNoFolder()
    {
        // Arrange
        Exception thrown = Should.Throw<FormatException>(() => int.Parse("x", CultureInfo.InvariantCulture));

        // Act
        ErrorReportException report = ErrorReportException.From(thrown);

        // Assert: the folder is the build machine's, with the name of whoever built it.
        report.Frames.Select(frame => frame.FileName)
            .Where(name => name is not null && name.IndexOfAny(['\\', '/']) >= 0)
            .ShouldBeEmpty();
        report.Frames.Select(frame => frame.FileName).ShouldContain($"{nameof(ErrorReportExceptionTests)}.cs");
    }

    [Fact]
    public void From_AThrownException_KeepsALineOnlyWhereThereIsASourceFile()
    {
        // Arrange: the first frames are .NET's own parser, which comes with no symbols.
        Exception thrown = Should.Throw<FormatException>(() => int.Parse("x", CultureInfo.InvariantCulture));

        // Act
        ErrorReportException report = ErrorReportException.From(thrown);

        // Assert
        report.Frames[0].Module.ShouldStartWith("System.");
        report.Frames[0].Line.ShouldBeNull();
        report.Frames.First(frame => frame.FileName == $"{nameof(ErrorReportExceptionTests)}.cs").Line.ShouldNotBeNull().ShouldBeGreaterThan(0);
    }

    [Fact]
    public void From_AnExceptionThatWrapsOthers_KeepsEveryOne()
    {
        // Arrange
        AggregateException exception = new(
            new InvalidOperationException("first", new FormatException("cause")),
            new FormatException("second"));

        // Act
        ErrorReportException report = ErrorReportException.From(exception);

        // Assert
        report.InnerExceptions.Select(inner => inner.Message).ShouldBe(["first", "second"]);
        report.InnerExceptions[0].InnerExceptions.ShouldHaveSingleItem().Type.ShouldBe("System.FormatException");
    }

    [Fact]
    public void From_AMethodThatBelongsToNoType_KeepsItsFrameWithAnEmptyModule()
    {
        // Arrange: a compiled expression is such a method.
        Action throws = Expression.Lambda<Action>(Expression.Throw(Expression.New(typeof(InvalidOperationException)))).Compile();
        Exception thrown = Should.Throw<InvalidOperationException>(throws);

        // Act
        ErrorReportException report = ErrorReportException.From(thrown);

        // Assert
        report.Frames[0].Module.ShouldBeEmpty();
        report.Frames[0].Function.ShouldNotBeEmpty();
    }

    [Fact]
    public void From_AnExceptionNobodyThrew_HasNoFrames()
    {
        ErrorReportException.From(new InvalidOperationException("never thrown")).Frames.ShouldBeEmpty();
    }

    private static async Task FailLaterAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("later");
    }
}

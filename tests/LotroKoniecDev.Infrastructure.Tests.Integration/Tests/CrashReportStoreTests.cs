using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>The crash marker against the real filesystem (spec 0020). The file-in-use case needs Windows, so it lives in <c>Tests.Infrastructure</c>.</summary>
public sealed class CrashReportStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-crash-report-tests-{Guid.NewGuid():N}", "data");

    private string MarkerPath => Path.Combine(_folder, "crash-report.json");

    public void Dispose()
    {
        string root = Path.GetDirectoryName(_folder)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Take_AfterACrash_GivesBackEveryValueAndDeletesTheFile()
    {
        // Arrange
        CrashReportStore sut = new(_folder);
        CrashReport crash = Crash("Zażółć");

        // Act
        Result written = sut.Write(crash);
        TakenCrashReport? taken = sut.Take();

        // Assert: records compare their lists by reference, so the two reports are compared as text.
        written.IsSuccess.ShouldBeTrue();
        taken.ShouldNotBeNull().Deleted.ShouldBeTrue();
        JsonSerializer.Serialize(taken.Report).ShouldBe(JsonSerializer.Serialize(crash));
        File.Exists(MarkerPath).ShouldBeFalse();
    }

    [Fact]
    public void Take_ASecondTime_FindsNothing()
    {
        // Arrange
        CrashReportStore sut = new(_folder);
        sut.Write(Crash("x"));
        sut.Take();

        // Act
        TakenCrashReport? second = sut.Take();

        // Assert
        second.ShouldBeNull();
    }

    [Fact]
    public void Take_NoCrashAndNoFolder_FindsNothing()
    {
        new CrashReportStore(_folder).Take().ShouldBeNull();
    }

    [Fact]
    public void Write_ASecondCrash_ReplacesTheFirst()
    {
        // Arrange
        CrashReportStore sut = new(_folder);
        sut.Write(Crash("the first, with a much longer message"));

        // Act
        sut.Write(Crash("the second"));

        // Assert
        sut.Take().ShouldNotBeNull().Report.ShouldNotBeNull().Failure.Message.ShouldBe("the second");
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{\"failure\":{\"step\":\"crash\"")]
    [InlineData("{}")]
    [InlineData("{\"failure\":null,\"occurredAt\":\"2026-12-13T10:00:00+00:00\",\"versions\":null,\"logLength\":1}")]
    public void Take_AFileThatHoldsNoWholeReport_GivesNoReportAndDeletesIt(string contents)
    {
        // Arrange
        Directory.CreateDirectory(_folder);
        File.WriteAllText(MarkerPath, contents);

        // Act
        TakenCrashReport? taken = new CrashReportStore(_folder).Take();

        // Assert
        taken.ShouldNotBeNull().Report.ShouldBeNull();
        taken.Deleted.ShouldBeTrue();
        File.Exists(MarkerPath).ShouldBeFalse();
    }

    [Fact]
    public void Write_AnExceptionNestedTooDeep_FailsAndDoesNotThrow()
    {
        // Arrange
        ErrorReportException nested = new("System.Exception", "the innermost", [], []);
        for (int i = 0; i < 100; i++)
        {
            nested = new ErrorReportException("System.Exception", "outer", [], [nested]);
        }

        CrashReport crash = Crash("x") with { Failure = new ErrorReportFailure("crash", "App.Crashed", "x", nested) };

        // Act
        Result written = new CrashReportStore(_folder).Write(crash);

        // Assert
        written.Error.Code.ShouldBe(DomainErrors.ErrorReport.FileSystemErrorCode);
    }

    [Fact]
    public void Write_AFolderThatCannotBeMade_FailsAndDoesNotThrow()
    {
        // Arrange: a file stands where the folder should be.
        Directory.CreateDirectory(Path.GetDirectoryName(_folder)!);
        File.WriteAllText(_folder, "a file");

        // Act
        Result written = new CrashReportStore(_folder).Write(Crash("x"));

        // Assert
        written.Error.Code.ShouldBe(DomainErrors.ErrorReport.FileSystemErrorCode);
    }

    private static CrashReport Crash(string message) =>
        new(
            new ErrorReportFailure(
                "crash",
                "App.Crashed",
                message,
                new ErrorReportException(
                    "System.Exception", message, [new ErrorReportFrame("A.B", "C", null, null)], [new ErrorReportException("T", "i", [], [])])),
            new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero),
            new ErrorReportVersions("0.2.1", "10.0.26300.0", "10.0.1"),
            LogLength: 1234);
}

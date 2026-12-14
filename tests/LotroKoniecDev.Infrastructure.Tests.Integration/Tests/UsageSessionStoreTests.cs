using System.Text.Json;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>The usage statistics file against the real filesystem (spec 0021).</summary>
public sealed class UsageSessionStoreTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-usage-session-tests-{Guid.NewGuid():N}", "data");

    private string FilePath => Path.Combine(_folder, "session.json");

    public void Dispose()
    {
        string root = Path.GetDirectoryName(_folder)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Read_AfterAWrite_GivesBackEveryValue()
    {
        // Arrange
        UsageSessionStore sut = new(_folder);
        UsageSessionRecord record = Record();

        // Act
        Result written = sut.Write(record);
        Result<UsageSessionRecord?> read = sut.Read();

        // Assert: records compare their lists by reference, so the two are compared as text.
        written.IsSuccess.ShouldBeTrue();
        JsonSerializer.Serialize(read.Value.ShouldNotBeNull()).ShouldBe(JsonSerializer.Serialize(record));
        Directory.GetFiles(_folder).ShouldBe([FilePath]);
    }

    [Fact]
    public void Read_NoFileAndNoFolder_FindsNothing()
    {
        // Act
        Result<UsageSessionRecord?> read = new UsageSessionStore(_folder).Read();

        // Assert
        read.IsSuccess.ShouldBeTrue();
        read.Value.ShouldBeNull();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{"appVersion":"0.4.0","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":null}""")]
    [InlineData("""{"appVersion":"0.4.0","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":null,"pending":null}""")]
    [InlineData("""{"appVersion":null,"installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":null,"pending":[]}""")]
    [InlineData("""{"appVersion":" ","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":null,"pending":[]}""")]
    [InlineData("""{"appVersion":"0.4.0","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":null,"pending":[null]}""")]
    [InlineData("""{"appVersion":"0.4.0","installationId":"00000000-0000-0000-0000-000000000000","current":null,"pending":[]}""")]
    [InlineData("""{"appVersion":"0.4.0","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":{"sessionId":"00000000-0000-0000-0000-000000000000","startedAt":"2026-12-14T10:00:00Z","endedAt":null,"isInitSent":false},"pending":[]}""")]
    public void Read_AFileThatIsNotARecord_Fails(string contents)
    {
        // Arrange
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, contents);

        // Act
        Result<UsageSessionRecord?> read = new UsageSessionStore(_folder).Read();

        // Assert
        read.IsFailure.ShouldBeTrue();
    }

    [Theory]
    [InlineData("\"crashed\"", true)]
    [InlineData("\"exploded\"", false)]
    [InlineData("2", false)]
    public void Read_AStatus_TakesOnlySentrysNames(string status, bool isRead)
    {
        // Arrange: a number would pass any value an enum can hold.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, $$"""
            {"appVersion":"0.4.0","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":null,"pending":[
              {"sessionId":"8333339f-5675-4f89-a9a0-1c935255ab58","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41",
               "init":true,"startedAt":"2026-12-14T10:00:00Z","timestamp":"2026-12-14T10:00:00Z","status":{{status}},
               "errors":1,"appVersion":"0.4.0"}]}
            """);

        // Act
        Result<UsageSessionRecord?> read = new UsageSessionStore(_folder).Read();

        // Assert
        read.IsSuccess.ShouldBe(isRead);
    }

    [Theory]
    [InlineData("8333339f-5675-4f89-a9a0-1c935255ab58", "00000000-0000-0000-0000-000000000000", "0.4.0")]
    [InlineData("00000000-0000-0000-0000-000000000000", "2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41", "0.4.0")]
    [InlineData("8333339f-5675-4f89-a9a0-1c935255ab58", "2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41", " ")]
    public void Read_AnUpdateWithAnEmptyIdOrVersion_Fails(string sessionId, string installationId, string appVersion)
    {
        // Arrange: every such update would fail our own check before the send and be dropped.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, $$"""
            {"appVersion":"0.4.0","installationId":"2d6f0d3c-6c1f-4a3e-9e5b-0d3b1f2a7c41","current":null,"pending":[
              {"sessionId":"{{sessionId}}","installationId":"{{installationId}}",
               "init":true,"startedAt":"2026-12-14T10:00:00Z","timestamp":"2026-12-14T10:00:00Z","status":"ok",
               "errors":0,"appVersion":"{{appVersion}}"}]}
            """);

        // Act
        Result<UsageSessionRecord?> read = new UsageSessionStore(_folder).Read();

        // Assert
        read.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public void Write_AFolderThatCannotBeMade_FailsAndLeavesNoTemporaryFile()
    {
        // Arrange: a file stands where the data folder should be.
        string root = Path.GetDirectoryName(_folder)!;
        Directory.CreateDirectory(root);
        File.WriteAllText(_folder, "not a folder");

        // Act
        Result written = new UsageSessionStore(_folder).Write(Record());

        // Assert
        written.IsFailure.ShouldBeTrue();
        Directory.GetFiles(root).ShouldBe([_folder]);
    }

    [Fact]
    public void Delete_AFile_RemovesIt()
    {
        // Arrange
        UsageSessionStore sut = new(_folder);
        sut.Write(Record());

        // Act
        Result deleted = sut.Delete();

        // Assert
        deleted.IsSuccess.ShouldBeTrue();
        File.Exists(FilePath).ShouldBeFalse();
    }

    [Fact]
    public void Delete_AfterAWriteKilledHalfway_RemovesItsLeftoverToo()
    {
        // Arrange: the temporary file holds the installation id as well.
        UsageSessionStore sut = new(_folder);
        sut.Write(Record());
        File.WriteAllText($"{FilePath}.k3j2h1g0.tmp", "the id of an earlier write");

        // Act
        Result deleted = sut.Delete();

        // Assert
        deleted.IsSuccess.ShouldBeTrue();
        Directory.GetFiles(_folder).ShouldBeEmpty();
    }

    [Fact]
    public void Delete_NoFileAndNoFolder_Succeeds()
    {
        // Act
        Result deleted = new UsageSessionStore(_folder).Delete();

        // Assert
        deleted.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Write_ASecondTime_ReplacesTheFile()
    {
        // Arrange
        UsageSessionStore sut = new(_folder);
        sut.Write(Record());

        // Act
        sut.Write(Record() with { AppVersion = "0.5.0", Pending = [] });

        // Assert
        sut.Read().Value.ShouldNotBeNull().AppVersion.ShouldBe("0.5.0");
        Directory.GetFiles(_folder).ShouldBe([FilePath]);
    }

    private static UsageSessionRecord Record()
    {
        Guid installationId = Guid.NewGuid();
        UsageSessionState session = new(Guid.NewGuid(), Start, EndedAt: Start.AddHours(1), IsInitSent: true);
        return new UsageSessionRecord(
            "0.4.0",
            installationId,
            session,
            [new UsageSessionUpdate(Guid.NewGuid(), installationId, Init: false, Start, Start.AddMinutes(3), UsageSessionStatus.Abnormal, 0, "0.3.0")]);
    }
}

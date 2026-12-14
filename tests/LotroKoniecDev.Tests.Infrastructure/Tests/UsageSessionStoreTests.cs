using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The usage statistics file while another program, such as an antivirus or a backup tool, holds it (spec 0021). Only
/// Windows refuses a delete of a file in use, so this case lives here.
/// </summary>
public sealed class UsageSessionStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"lotro-usage-session-held-{Guid.NewGuid():N}", "data");

    public void Dispose()
    {
        string root = Path.GetDirectoryName(_folder)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ReadWriteAndDelete_AFileAnotherProgramHolds_FailWithAResultAndLeaveNoTemporaryFile()
    {
        // Arrange
        UsageSessionStore sut = new(_folder);
        UsageSessionRecord record = new("0.4.0", Guid.NewGuid(), Current: null, []);
        sut.Write(record).IsSuccess.ShouldBeTrue();
        string path = Path.Combine(_folder, UsageSessionStore.FileName);
        Result<UsageSessionRecord?> read;
        Result written;
        Result deleted;

        // Act
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            read = sut.Read();
            written = sut.Write(record with { AppVersion = "0.5.0" });
            deleted = sut.Delete();
        }

        // Assert
        read.IsFailure.ShouldBeTrue();
        written.IsFailure.ShouldBeTrue();
        deleted.IsFailure.ShouldBeTrue();
        Directory.GetFiles(_folder).ShouldBe([path]);
    }
}

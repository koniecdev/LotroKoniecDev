using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.Infrastructure.Storage;
using Serilog;
using Serilog.Core;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>The app reads its log while its own logger holds the file open. Only Windows refuses a wrong open here.</summary>
public sealed class DesktopLogReaderTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"lotro-live-log-tests-{Guid.NewGuid():N}.log");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void ReadTail_WhileTheAppsLoggerHoldsTheFile_GivesTheLinesWrittenSoFar()
    {
        // Arrange: the same sink and template as the app.
        using Logger logger = new LoggerConfiguration().MinimumLevel.Debug()
            .WriteTo.File(_path, outputTemplate: Program.LogOutputTemplate)
            .CreateLogger();
        DesktopLogReader sut = new(_path);
        logger.Information("the crash: zażółć");

        // Act
        long lengthAtTheCrash = sut.ReadLength();
        logger.Information("the next start");
        string tail = sut.ReadTail(lengthAtTheCrash);

        // Assert
        tail.ShouldContain("the crash: zażółć");
        tail.ShouldNotContain("the next start");
    }
}

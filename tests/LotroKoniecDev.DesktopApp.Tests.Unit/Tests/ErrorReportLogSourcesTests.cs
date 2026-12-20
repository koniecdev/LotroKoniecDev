using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

public sealed class ErrorReportLogSourcesTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Constructor_AMissingReader_Throws(bool theAppsLogIsMissing)
    {
        // Arrange
        IDesktopLogReader reader = Substitute.For<IDesktopLogReader>();
        IDesktopLogReader? appLog = theAppsLogIsMissing ? null : reader;
        IDesktopLogReader? installerLog = theAppsLogIsMissing ? reader : null;

        // Act & Assert
        Should.Throw<ArgumentNullException>(() => new ErrorReportLogSources(appLog!, installerLog!));
    }

    [Fact]
    public void For_ALogWithNoSource_Throws()
    {
        // Arrange
        ErrorReportLogSources sut = new(Substitute.For<IDesktopLogReader>(), Substitute.For<IDesktopLogReader>());

        // Act & Assert
        Should.Throw<ArgumentOutOfRangeException>(() => sut.For((ErrorReportLog)2));
    }
}

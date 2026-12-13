using System.Net.Sockets;
using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>What the app reads from this computer for a report: the names to remove and the versions to send.</summary>
public sealed class ErrorReportComputerTests
{
    [Fact]
    public void ComputerNames_OfThisComputer_AreTheOnesWindowsGives()
    {
        // Act
        ComputerNames names = ComputerNames.Current();

        // Assert
        names.AccountName.ShouldBe(Environment.UserName);
        names.ProfilePath.ShouldBe(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        names.MachineName.ShouldBe(Environment.MachineName);
        names.HostName.ShouldNotBeEmpty();
    }

    [Fact]
    public void ComputerNames_TheDnsNameIsRefused_LeavesItEmptyAndKeepsTheOthers()
    {
        // Act
        ComputerNames names = ComputerNames.Current(() => throw new SocketException());

        // Assert
        names.HostName.ShouldBeEmpty();
        names.AccountName.ShouldBe(Environment.UserName);
    }

    [Fact]
    public void ErrorReportVersions_OfThisComputer_NameTheAppWindowsAndDotNetInThatOrder()
    {
        // Act
        ErrorReportVersions versions = ErrorReportVersions.Current("0.2.0");

        // Assert
        versions.App.ShouldBe("0.2.0");
        versions.OperatingSystem.ShouldBe(Environment.OSVersion.Version.ToString());
        versions.Runtime.ShouldBe(Environment.Version.ToString());
    }

    [Fact]
    public void ErrorReportVersions_WithNoAppVersion_Throws()
    {
        Should.Throw<ArgumentException>(() => ErrorReportVersions.Current(" "));
    }
}

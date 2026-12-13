using System.Diagnostics;
using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.Tests.Infrastructure.Shared;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>How the app hands a link or a folder to Windows Explorer. These tests start nothing.</summary>
[Collection(EnvironmentVariableCollection.Name)]
public sealed class WindowsExplorerTests
{
    private const string Policy = "https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app";

    [Fact]
    public void StartInfoFor_AnAddress_StartsWindowsOwnExplorerWithItAsTheOnlyArgument()
    {
        // Act
        ProcessStartInfo startInfo = WindowsExplorer.StartInfoFor(Policy);

        // Assert
        startInfo.FileName.ShouldBe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        File.Exists(startInfo.FileName).ShouldBeTrue();
        startInfo.ArgumentList.ShouldBe([Policy]);
        startInfo.UseShellExecute.ShouldBeFalse();
    }

    [Fact]
    public void StartInfoFor_APlayerWhoChangedTheWindowsVariable_StillStartsWindowsOwnExplorer()
    {
        // Arrange: the player's own registry can change the variable, and the app runs as administrator (ADR-0069).
        string expected = WindowsExplorer.StartInfoFor(Policy).FileName;
        string? original = Environment.GetEnvironmentVariable("windir");

        try
        {
            Environment.SetEnvironmentVariable("windir", @"C:\Users\Public\fake");

            // Act
            string fileName = WindowsExplorer.StartInfoFor(Policy).FileName;

            // Assert
            fileName.ShouldBe(expected);
            fileName.ShouldNotContain("fake");
        }
        finally
        {
            Environment.SetEnvironmentVariable("windir", original);
        }
    }
}

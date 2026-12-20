using System.Text.RegularExpressions;
using LotroKoniecDev.Infrastructure.AppUpdating;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The installer writes the marker of an unfinished install and the app reads it (spec 0016). A name that
/// differs on one side would make every failed install that left mixed files look finished.
/// </summary>
public sealed partial class UnfinishedInstallMarkerNameTests
{
    [Fact]
    public void UnfinishedInstallName_InTheInstallerScript_IsTheAppsOwnName()
    {
        // Arrange
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "LotroPoPolsku.iss"));

        // Act
        Match declared = UnfinishedInstallNameLine().Match(script);

        // Assert
        declared.Success.ShouldBeTrue();
        declared.Groups["value"].Value.ShouldBe(AppUpdateWorkspace.UnfinishedInstallMarkerName);
    }

    [Fact]
    public void UpdatesFolder_InTheInstallerScript_IsTheAppsOwnFolder()
    {
        // Arrange
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "LotroPoPolsku.iss"));

        // Act
        Match declared = UpdatesFolderLine().Match(script);

        // Assert
        declared.Success.ShouldBeTrue();
        declared.Groups["value"].Value.ShouldBe(AppUpdateWorkspace.FolderName);
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "LotroKoniecDev.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new DirectoryNotFoundException("No folder above the tests holds LotroKoniecDev.slnx.");
    }

    [GeneratedRegex(@"^\s*UnfinishedInstallName\s*=\s*'(?<value>[^']*)';", RegexOptions.Multiline)]
    private static partial Regex UnfinishedInstallNameLine();

    [GeneratedRegex(@"^\s*UpdatesFolderName\s*=\s*'(?<value>[^']*)';", RegexOptions.Multiline)]
    private static partial Regex UpdatesFolderLine();
}

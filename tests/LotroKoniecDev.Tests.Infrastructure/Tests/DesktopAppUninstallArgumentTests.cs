using System.Text.RegularExpressions;
using LotroKoniecDev.DesktopApp.Presentation.Uninstall;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The uninstaller starts the app with a flag (spec 0022). A silent uninstall never starts it, so the release test
/// cannot see a flag the app does not know: the app would then open its whole window and the uninstall would wait.
/// </summary>
public sealed partial class DesktopAppUninstallArgumentTests
{
    [Fact]
    public void RestoreEnglishArgument_InTheInstallerScript_IsTheAppsOwnFlag()
    {
        // Arrange
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "LotroPoPolsku.iss"));

        // Act
        Match declared = RestoreEnglishArgumentLine().Match(script);

        // Assert
        declared.Success.ShouldBeTrue();
        declared.Groups["value"].Value.ShouldBe(EnglishRestoreQuestion.Argument);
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

    [GeneratedRegex(@"^\s*RestoreEnglishArgument\s*=\s*'(?<value>[^']*)';", RegexOptions.Multiline)]
    private static partial Regex RestoreEnglishArgumentLine();
}

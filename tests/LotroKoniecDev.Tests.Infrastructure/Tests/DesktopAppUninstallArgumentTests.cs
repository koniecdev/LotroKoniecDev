using System.Text.RegularExpressions;
using LotroKoniecDev.DesktopApp.Presentation.Uninstall;
using LotroKoniecDev.Tests.Infrastructure.Shared;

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
        string script = File.ReadAllText(Path.Combine(RepositoryFolder.Find(), "installer", "LotroPoPolsku.iss"));

        // Act
        Match declared = RestoreEnglishArgumentLine().Match(script);

        // Assert
        declared.Success.ShouldBeTrue();
        declared.Groups["value"].Value.ShouldBe(EnglishRestoreQuestion.Argument);
    }

    [GeneratedRegex(@"^\s*RestoreEnglishArgument\s*=\s*'(?<value>[^']*)';", RegexOptions.Multiline)]
    private static partial Regex RestoreEnglishArgumentLine();
}

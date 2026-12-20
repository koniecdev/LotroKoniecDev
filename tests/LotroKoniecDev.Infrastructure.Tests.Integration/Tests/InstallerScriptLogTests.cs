using System.Text.RegularExpressions;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// A report of a failed update sends the installer's log, and the app can remove only the player's own names from it
/// (#1723). So no line the installer script logs may name a Windows account.
/// </summary>
public sealed partial class InstallerScriptLogTests
{
    [Fact]
    public void LogCalls_InTheInstallerScript_NameNoWindowsAccount()
    {
        // Arrange
        string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "LotroPoPolsku.iss"));

        // Act
        List<string> logCalls = LogCall().Matches(script).Select(match => match.Value).ToList();

        // Assert
        logCalls.ShouldNotBeEmpty();
        logCalls.Where(call => AccountName().IsMatch(call)).ShouldBeEmpty();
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

    /// <summary>A call runs to the semicolon that ends it, over more than one line too.</summary>
    [GeneratedRegex(@"\bLog\([^;]*")]
    private static partial Regex LogCall();

    /// <summary>The ways an Inno Setup script reads an account's name.</summary>
    [GeneratedRegex(@"GetUserNameString|DesktopUser|\{username\}|USERNAME", RegexOptions.IgnoreCase)]
    private static partial Regex AccountName();
}

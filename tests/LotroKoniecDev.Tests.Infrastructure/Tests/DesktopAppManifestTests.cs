using System.Text;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The manifest Windows reads from <c>LotroPoPolsku.exe</c>. The project ships its own manifest, so the
/// level it asks for is there only if the file says so.
/// </summary>
public sealed class DesktopAppManifestTests
{
    [Fact]
    public void LotroPoPolskuExe_EmbeddedManifest_AsksForNoAdminRights()
    {
        // Arrange: the referenced exe is copied next to this suite's own assembly.
        string exePath = Path.Combine(AppContext.BaseDirectory, "LotroPoPolsku.exe");

        // Act
        string exeContent = Encoding.Latin1.GetString(File.ReadAllBytes(exePath));

        // Assert: a plain bool, so a failure does not print the whole binary.
        exeContent.Contains("<requestedExecutionLevel level=\"asInvoker\"", StringComparison.Ordinal).ShouldBeTrue(
            "The app runs without admin rights (owner decision of 2026-12-13 on #1707). The level must stay written out: " +
            "with none, Windows may redirect a 32-bit app's refused writes, and a patch would seem to work.");
    }
}

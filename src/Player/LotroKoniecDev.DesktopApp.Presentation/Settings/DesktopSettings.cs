namespace LotroKoniecDev.DesktopApp.Presentation.Settings;

/// <param name="GameFolder">The folder that holds the game file, or <c>null</c> before one is found or picked.</param>
/// <param name="TranslationFileOverride">The player's own <c>polish.txt</c>, or <c>null</c> for the downloaded one (#42).</param>
/// <remarks>No setting chooses the translation server: the app always uses the built-in one (ADR-0033, #1481).</remarks>
public sealed record DesktopSettings(
    string? GameFolder,
    string? TranslationFileOverride,
    bool AutoPatchOnLaunch)
{
    /// <summary>Auto-patch is on (owner decisions on #43).</summary>
    public static DesktopSettings Default { get; } = new(null, null, true);
}

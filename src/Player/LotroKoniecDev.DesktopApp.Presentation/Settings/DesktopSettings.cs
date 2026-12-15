namespace LotroKoniecDev.DesktopApp.Presentation.Settings;

/// <param name="GameFolder">The folder that holds the game file, or <c>null</c> before one is found or picked.</param>
/// <param name="TranslationFileOverride">The player's own <c>polish.txt</c>, or <c>null</c> for the downloaded one (#42).</param>
/// <param name="TranslationEnabled">
/// „Spolszczenie” in the settings window. Off, „Graj” gives the game a clean English text file and only starts
/// the launcher (spec 0022, owner decision of 2026-12-14, which reverses decision 2 on #1668).
/// </param>
/// <remarks>No setting chooses the translation server: the app always uses the built-in one (ADR-0033, #1481).</remarks>
public sealed record DesktopSettings(
    string? GameFolder,
    string? TranslationFileOverride,
    bool TranslationEnabled = true)
{
    public static DesktopSettings Default { get; } = new(null, null);
}

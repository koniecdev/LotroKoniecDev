namespace LotroKoniecDev.DesktopApp.Presentation.Settings;

/// <param name="GameFolder">The folder that holds the game file, or <c>null</c> before one is found or picked.</param>
/// <param name="TranslationFileOverride">The player's own <c>polish.txt</c>, or <c>null</c> for the downloaded one (#42).</param>
/// <remarks>
/// No setting chooses the translation server: the app always uses the built-in one (ADR-0033, #1481).
/// No setting turns the patch off either: „Graj” always applies the translation (#1668).
/// </remarks>
public sealed record DesktopSettings(
    string? GameFolder,
    string? TranslationFileOverride)
{
    public static DesktopSettings Default { get; } = new(null, null);
}

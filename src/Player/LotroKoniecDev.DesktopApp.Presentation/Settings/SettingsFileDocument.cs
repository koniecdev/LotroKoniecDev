namespace LotroKoniecDev.DesktopApp.Presentation.Settings;

/// <summary>
/// The shape of <c>config.json</c>. Every field may be missing, because the player can edit the file.
/// The value of a key the app does not know, such as an old <c>serverAddress</c> or <c>autoPatch</c>, is
/// never read, and the next save drops the key.
/// </summary>
internal sealed record SettingsFileDocument(
    string? GameFolder,
    string? TranslationFile,
    bool TranslationEnabled)
{
    public static SettingsFileDocument From(DesktopSettings settings) =>
        new(settings.GameFolder, settings.TranslationFileOverride, settings.TranslationEnabled);
}

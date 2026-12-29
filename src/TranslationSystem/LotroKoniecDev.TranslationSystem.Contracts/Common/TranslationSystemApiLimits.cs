namespace LotroKoniecDev.TranslationSystem.Contracts.Common;

/// <summary>
/// The API reads no more than this, and the website sends no more, so the two ends cannot disagree. The two
/// endpoints that take a file have their own limit (<see cref="Import.ImportUploadLimits"/>).
/// </summary>
public static class TranslationSystemApiLimits
{
    /// <summary>In bytes (1 MB). The longest text the game takes needs about 200 KB as JSON.</summary>
    public const long MaxRequestBodyBytes = 1024 * 1024;
}

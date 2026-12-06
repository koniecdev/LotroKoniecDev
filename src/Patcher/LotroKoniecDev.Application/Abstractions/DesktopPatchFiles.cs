namespace LotroKoniecDev.Application.Abstractions;

/// <summary>The desktop app's patch state for one game file (#42).</summary>
/// <param name="WorkingTranslationFilePath">The copy every patch reads, with its <c>.ledger</c> and <c>.iterations</c> next to it.</param>
/// <param name="GameVersionFilePath">The stored game version and the hash of the last translation file that applied rows.</param>
public sealed record DesktopPatchFiles(string WorkingTranslationFilePath, string GameVersionFilePath);

namespace LotroKoniecDev.TranslationSystem.Contracts.GameVersions;

/// <summary>
/// The corrected number of a version that was registered with a wrong one (ADR-0089), in the dotted
/// notation, for example <c>49.2</c>.
/// </summary>
public sealed record RenumberGameVersionRequest(string Version);

namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>The game's folder name from its app manifest, set only when it is one plain folder name.</summary>
public sealed record SteamInstallFolder(
    string File,
    SteamFileStatus Status,
    string? Name,
    FileSystemProblem? Problem);

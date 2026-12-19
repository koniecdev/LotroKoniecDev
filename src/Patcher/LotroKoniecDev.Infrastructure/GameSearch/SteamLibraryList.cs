namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>The libraries as Steam's list names them, not checked yet: the caller decides which paths it may touch.</summary>
public sealed record SteamLibraryList(
    string File,
    SteamFileStatus Status,
    IReadOnlyList<string> Libraries,
    FileSystemProblem? Problem);

namespace LotroKoniecDev.Infrastructure.GameSearch;

public sealed record GameFileWalkResult(
    IReadOnlyList<string> Hits,
    int FoldersRead,
    int FoldersRefused,
    int LinksSkipped,
    int SystemFoldersSkipped,
    IReadOnlyList<GivenUpFolder> GivenUp);

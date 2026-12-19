namespace LotroKoniecDev.Infrastructure.GameSearch;

internal sealed record SteamKeyValues(SteamFileStatus Status, IReadOnlyList<SteamKeyValue> Pairs);

namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>One value with the keys that lead to it from the file's root, outermost first.</summary>
internal sealed record SteamKeyValue(IReadOnlyList<string> Keys, string Value);

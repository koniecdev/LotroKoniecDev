namespace LotroKoniecDev.TranslationSystem.API.Extensions;

/// <summary>
/// A search term as an ILIKE pattern. LOTRO source text contains both % and _, so they must match themselves.
/// </summary>
internal static class LikePattern
{
    public const string EscapeCharacter = "\\";

    public static string Containing(string term)
        => $"%{Escape(term)}%";

    private static string Escape(string term)
        => term
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
}

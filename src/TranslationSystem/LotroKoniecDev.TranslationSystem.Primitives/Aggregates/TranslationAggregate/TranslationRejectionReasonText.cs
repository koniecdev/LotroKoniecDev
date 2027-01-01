namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;

/// <summary>
/// How a reason of a send-back is stored (spec 0014). The editor compares a typed reason with the stored one,
/// so the API and the website use this one copy.
/// </summary>
public static class TranslationRejectionReasonText
{
    /// <summary>A browser posts every line break as CRLF. No reason is an empty one.</summary>
    public static string Clean(string? reason) =>
        (UnsupportedCharacters.RemoveFrom(reason) ?? string.Empty)
        .Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace('\r', '\n')
        .Trim();
}

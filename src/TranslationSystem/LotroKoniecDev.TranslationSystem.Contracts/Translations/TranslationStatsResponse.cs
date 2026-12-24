namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The mini-dashboard counters (M3-05), over the rows that are not removed. Counters only; this is not
/// analytics.
/// <list type="bullet">
/// <item><see cref="Total"/>: the rows with something to translate (#1421).</item>
/// <item><see cref="Translated"/>: rows that have Polish, whether draft, approved or invalidated.</item>
/// <item><see cref="Remaining"/>: <c>Total - Approved</c>.</item>
/// <item><see cref="NothingToTranslate"/>: the rows the other counters leave out, because their English has
/// nothing to put into Polish.</item>
/// </list>
/// </summary>
public sealed record TranslationStatsResponse(
    int Total,
    int Translated,
    int Approved,
    int Remaining,
    int NothingToTranslate);
